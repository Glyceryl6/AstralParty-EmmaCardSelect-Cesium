#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using CesiumLoader.SDK.Logging;
using Core.Net;
using Core.Scene;
using FairyGUI;
using GameLogic;
using party.protocol;
using UI;
using UnityEngine;

namespace EmmaCardSelect.Features {
    /// <summary>仅在明确开启的单人/机器人测试中，观察本人技能的真实候选牌和一次人工确认的选牌结果。</summary>
    internal sealed class EmmaRetargetTest {
        private const string Tag = "EmmaCardSelect";
        private const string Prefix = "[改目标测试] ";
        private readonly EventCallback1 _capture;
        private bool _enabled, _observerReady, _castAccepted, _replaying, _armed, _includeSkill, _warned;
        private RoomInfo? _room;
        private long _roomStart, _castSn, _originalTarget, _candidateSn, _submittedSn, _newTarget;
        private DateTime _castAt;
        private int[]? _cards;
        private UILoseCardWindow? _view;
        private GComponent? _popup;
        private FieldInfo? _windowField, _snField;
        private int _selectedIndex = -1;
        private Attempt? _attempt;
        private string? _lastBlock;
        private enum Decision { None, Cancel, Normal, NextTarget, TargetOnly, TargetAndSkill }
        private Decision _decision;

        private sealed class Attempt {
            internal long Sn, Actor, OriginalTarget, NewTarget;
            internal int CardId, OriginalCount, NewCount;
            internal string LastSnapshot = "";
            internal DateTime NextPoll;
            internal bool? Ack;
            internal bool ResultSeen, NormalLater, Reported;
            internal DateTime Deadline;
        }

        internal EmmaRetargetTest() { _capture = CaptureClick; }
        internal bool IsArmed => _armed;

        internal void Configure(bool enabled) {
            _enabled = enabled;
            if (!enabled) Reset();
        }

        // 只记录本次原版发送过的单目标技能；不主动发起技能请求。
        internal void NoteCast(GameLogicManager game, UseEffectCardC2S req) {
            if (!_enabled || !EmmaSkillConfirmation.IsLocalEmma(game)) return;
            var room = game.room?.curRoomInfo;
            if (room == null || req.Info == null || req.Info.Sn <= 0) return;
            if (_attempt != null && !_attempt.Reported) Log("出现下一次技能发动，结束上一次结果观察；请结合前面的日志判断。");
            Reset();
            _room = room; _roomStart = room.StartTime; _castSn = req.Info.Sn; _castAt = DateTime.UtcNow;
            if (req.TargetIds.Count == 1) _originalTarget = req.TargetIds[0];
            Log("原版发动：sn=" + _castSn + "，目标=" + _originalTarget + "，目标数=" + req.TargetIds.Count);
        }

        internal void NoteCandidate(long sn, SelectCardC2S payload) {
            if (!_enabled || _room == null || _castSn <= 0 || _originalTarget <= 0 || sn <= 0 || _submittedSn == sn ||
                DateTime.UtcNow - _castAt > TimeSpan.FromSeconds(90)) return;
            // 需要服务端候选载荷明确给出相同目标，不能仅凭技能号或玩家身份猜测来源。
            if (payload.SkillId != 30802) return;
            if (payload.TargetPlayerId != _originalTarget || payload.CardIds.Count != 3) { Block("候选目标或数量与已观察的技能不符"); return; }
            if (_candidateSn != 0 && _candidateSn != sn) {
                _cards = null; Detach(); Block("同一次技能出现不同候选序号，不进行测试"); return;
            }
            var cards = new int[payload.CardIds.Count];
            for (int i = 0; i < cards.Length; i++) {
                cards[i] = payload.CardIds[i];
                if (cards[i] <= 0) return;
            }
            if (_candidateSn == sn) {
                if (_cards != null) for (int i = 0; i < cards.Length; i++) if (cards[i] != _cards[i]) {
                    _cards = null; Detach(); Block("同一候选序号的牌面发生变化，不进行测试"); break;
                }
                return;
            }
            _candidateSn = sn; _cards = cards;
            Log("候选已关联：发动sn=" + _castSn + "，选牌sn=" + sn + "，原目标=" + _originalTarget +
                "，skill=" + payload.SkillId + "，cards=" + string.Join(",", cards));
        }

        internal void Tick(GameLogicManager game, DateTime now, bool observerReady) {
            try {
                _observerReady = observerReady;
                if (!_enabled || _room == null) { Detach(); return; }
                if (!ReferenceEquals(game.room?.curRoomInfo, _room) || _room.StartTime != _roomStart || !EmmaSkillConfirmation.IsLocalEmma(game)) {
                    Reset(); return;
                }
                if (_attempt != null) ObserveHands(game, now, _attempt);
                string reason = Eligibility(game, out var view);
                if (reason.Length != 0 || view == null) {
                    Detach();
                    if (_candidateSn > 0 && _submittedSn != _candidateSn && reason != "原版选牌窗口尚未就绪") Block(reason);
                    return;
                }
                _lastBlock = null;
                if (!ReferenceEquals(_view, view)) {
                    Detach(); _view = view;
                    view.onClick.AddCapture(_capture);
                    Log("已连接本人选牌窗口；选一张牌并点击原版确定，即可选择测试方式。sn=" + _candidateSn);
                }
                if (_popup == null) return;
                if (_popup.isDisposed || !_popup.onStage || SelectedIndex(view) != _selectedIndex) { ClosePopup(); return; }
                var choice = _decision;
                if (choice == Decision.None) return;
                int index = _selectedIndex;
                ClosePopup();
                if (choice == Decision.Cancel) return;
                if (choice == Decision.NextTarget) {
                    var choices = AlternativeBots(game);
                    if (choices.Count == 0 || _cards == null) return;
                    int next = choices.IndexOf(_newTarget);
                    _newTarget = choices[(next + 1) % choices.Count];
                    _selectedIndex = index;
                    ShowPopup(game, _cards[index]);
                    return;
                }
                // 只有此人工确认触发的同步原版按钮调用允许测试字段；倒计时及其他请求不被改动。
                _replaying = true;
                _armed = choice == Decision.TargetOnly || choice == Decision.TargetAndSkill;
                _includeSkill = choice == Decision.TargetAndSkill;
                _selectedIndex = index;
                try {
                    view.btn_Select.onClick.Call();
                    if (_armed && _submittedSn != _candidateSn)
                        SdkLog.Warn(Tag, Prefix + "未确认测试请求经过观察入口，不自动重试。");
                }
                finally { _armed = false; _includeSkill = false; _replaying = false; _selectedIndex = -1; }
            } catch (Exception ex) {
                _armed = false; Detach();
                if (!_warned) { _warned = true; SdkLog.Warn(Tag, Prefix + "处理失败，未自动重试：" + ex.Message); }
            }
        }

        private string Eligibility(GameLogicManager game, out UILoseCardWindow? view) {
            view = null;
            if (!_enabled || _room == null || _cards == null || _candidateSn <= 0 || _submittedSn == _candidateSn)
                return "没有未提交的已关联候选";
            if (!ReferenceEquals(game.room?.curRoomInfo, _room) || _room.StartTime != _roomStart ||
                _room.State != party.model.Room.Types.State.Running || game.battle?.clientFinishReady != true || !EmmaSkillConfirmation.IsLocalEmma(game))
                return "当前对局已失效";
            if (DateTime.UtcNow - _castAt > TimeSpan.FromSeconds(90) || _room._finishSn.Contains(_candidateSn)) return "选牌操作已失效";
            if (_room.IsMatchRoom || _room.WatchCount > 0 || (_room.WatchPlayers?.Count ?? 0) > 0 || _room.Players.Count == 0) return "仅限无其他真人或观战者的非匹配测试房间";
            var self = game.battle?.GetSelfPlayerData();
            if (self?.player == null || self.Property.HP.Value <= 0 || self.player.Id == _originalTarget) return "请先指定存活的机器人为原目标";
            bool foundSelf = false, foundBot = false;
            foreach (var player in _room.Players) {
                if (player?.serverPlayer == null) return "房间玩家身份未确认";
                if (game.account.IsSelf(player.Id)) foundSelf = true;
                else if (!player.IsBot) return "房间存在其他真人玩家";
                else if (player.Id == _originalTarget) foundBot = true;
            }
            if (!foundSelf || !foundBot) return "未确认本人和原目标机器人的房间身份";
            var original = game.battle?.GetPlayerDataById(_originalTarget);
            if (original?.player == null || original.characterType != CharacterType.Hero || original.Property.HP.Value <= 0)
                return "原目标不是存活角色";
            if (AlternativeBots(game).Count == 0) return "至少需要两个存活的机器人（原目标与新目标）";
            if (!_castAccepted) return "尚未确认原版发动成功响应";
            if (!_observerReady || !NetManager.hasInstance || !NetManager.inst.IsConnected || NetManager.IsReturningToLogin)
                return "请求观察或网络未就绪";
            if (BattleSceneController.inst?.MarkManager?.IsActive == true) return "请先退出标记模式";
            if (!UIManager.hasInstance) return "原版选牌窗口尚未就绪";
            _windowField ??= typeof(UIManager).GetField("_cacheCardWindow", BindingFlags.Instance | BindingFlags.NonPublic);
            _snField ??= typeof(LoseCardWindow).GetField("_ActionSn", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_windowField == null || _snField == null) return "无法核对原版窗口序号";
            if (!(_windowField.GetValue(UIManager.inst) is LoseCardWindow window) || !window.isShowing ||
                !(window.contentPane is UILoseCardWindow candidate) || candidate.isDisposed || !candidate.onStage ||
                candidate.type?.selectedIndex != 4 || candidate.btn_Select == null || candidate.btn_Select.isDisposed ||
                !candidate.btn_Select.visible || !candidate.btn_Select.touchable || candidate.list_Card == null)
                return "原版选牌窗口尚未就绪";
            if (!(_snField.GetValue(window) is long windowSn) || windowSn != _candidateSn) return "窗口序号与服务端候选不符";
            view = candidate; return "";
        }

        private List<long> AlternativeBots(GameLogicManager game) {
            var result = new List<long>();
            if (_room == null) return result;
            foreach (var player in _room.Players) {
                if (player?.serverPlayer == null || !player.IsBot || player.Id == _originalTarget || game.account.IsSelf(player.Id)) continue;
                var data = game.battle?.GetPlayerDataById(player.Id);
                if (data?.player != null && data.characterType == CharacterType.Hero && data.Property.HP.Value > 0)
                    result.Add(player.Id);
            }
            return result;
        }

        private static int SelectedIndex(UILoseCardWindow view) {
            int selected = -1;
            for (int i = 0; i < view.list_Card.numChildren; i++) {
                if (!(view.list_Card.GetChildAt(i) is UILoseCard_Button_Large card) || card.selectedStatus?.selectedIndex != 1) continue;
                if (selected >= 0) return -1;
                selected = card.index;
            }
            return selected;
        }

        private void CaptureClick(EventContext context) {
            if (!_enabled || _replaying || _view == null || !GameLogicManager.hasInstance) return;
            try {
                bool isSelect = false;
                if (context.initiator is DisplayObject display) {
                    for (DisplayObject? item = display; item != null; item = item.parent)
                        if (ReferenceEquals(item.gOwner, _view.btn_Select)) { isSelect = true; break; }
                } else if (context.initiator is GObject obj) {
                    for (GObject? item = obj; item != null; item = item.parent)
                        if (ReferenceEquals(item, _view.btn_Select)) { isSelect = true; break; }
                }
                if (!isSelect || Eligibility(GameLogicManager.inst, out var view).Length != 0 || !ReferenceEquals(view, _view)) return;
                int index = SelectedIndex(_view);
                if (_cards == null || index < 0 || index >= _cards.Length) return; // 原版提示先选择卡牌。
                context.StopPropagation(); context.PreventDefault();
                if (_popup != null) return;
                var choices = AlternativeBots(GameLogicManager.inst);
                if (choices.Count == 0) return;
                if (!choices.Contains(_newTarget)) _newTarget = choices[0];
                _selectedIndex = index;
                ShowPopup(GameLogicManager.inst, _cards[index]);
            } catch (Exception ex) {
                ClosePopup(); SdkLog.Warn(Tag, Prefix + "测试弹窗不可用：" + ex.Message);
            }
        }

        private void ShowPopup(GameLogicManager game, int cardId) {
            var root = GRoot.inst;
            if (root == null || root.width < 320 || root.height < 320) throw new InvalidOperationException("界面尺寸不足");
            var overlay = new GComponent { opaque = true, touchable = true };
            _popup = overlay;
            overlay.SetSize(root.width, root.height); overlay.SetXY(0, 0);
            int layer = UIHelper.GetWindowConfig(UIWindowType.MessageBox)?.Layer ?? 0;
            for (int i = 0; i < root.numChildren; i++) layer = Math.Max(layer, root.GetChildAt(i).sortingOrder);
            overlay.sortingOrder = layer < int.MaxValue ? layer + 1 : layer;
            float w = Math.Min(740f, root.width - 24f), h = Math.Min(380f, root.height - 24f);
            float x = (root.width - w) / 2f, y = (root.height - h) / 2f;
            var gray = new Color(0.28f, 0.34f, 0.41f); var blue = new Color(0.24f, 0.48f, 0.68f); var test = new Color(0.49f, 0.30f, 0.19f);
            EmmaSkillConfirmation.AddRect(overlay, 0, 0, overlay.width, overlay.height, new Color(0, 0, 0, 0.55f), false);
            EmmaSkillConfirmation.AddRect(overlay, x, y, w, h, new Color(0.12f, 0.16f, 0.22f, 1f), true);
            EmmaSkillConfirmation.AddText(overlay, "艾玛改目标测试", x + 12, y + 6, w - 24, 44, 26, Color.white);
            string cardName = cardId.ToString();
            try { cardName = cardId.GetCardConfigure()?.NameID.GetLocal(UIStringType.Card) ?? cardName; } catch (Exception) { }
            string targetName = EmmaSelectionText.CharacterName(game.battle.GetPlayerDataById(_originalTarget)) ?? "原目标机器人";
            var nextTarget = game.battle.GetPlayerDataById(_newTarget);
            string newName = EmmaSelectionText.CharacterName(nextTarget) ?? "新目标机器人";
            EmmaSkillConfirmation.AddText(overlay, "已选：" + cardName + "\n原目标：" + targetName + "（座位" + (game.battle.GetPlayerDataById(_originalTarget).player.Slot + 1) + "）\n" +
                "新目标：" + newName + "（座位" + (nextTarget.player.Slot + 1) + "）\n测试会提交真实选牌结果，可能被忽略或拒绝。倒计时继续。",
                x + 12, y + 46, w - 24, h - 194, 19, Color.white);
            if (AlternativeBots(game).Count > 1)
                EmmaSkillConfirmation.AddButton(overlay, "切换新目标", x + 16, y + h - 136, w - 32, 36, gray, () => _decision = Decision.NextTarget);
            float bw = (w - 44) / 2f, by = y + h - 92;
            EmmaSkillConfirmation.AddButton(overlay, "返回选牌", x + 16, by, bw, 36, gray, () => _decision = Decision.Cancel);
            EmmaSkillConfirmation.AddButton(overlay, "原版确定", x + 28 + bw, by, bw, 36, blue, () => _decision = Decision.Normal);
            EmmaSkillConfirmation.AddButton(overlay, "测试：仅目标", x + 16, by + 44, bw, 36, test, () => _decision = Decision.TargetOnly);
            EmmaSkillConfirmation.AddButton(overlay, "测试：目标+技能", x + 28 + bw, by + 44, bw, 36, test, () => _decision = Decision.TargetAndSkill);
            root.AddChild(overlay);
            Log("已打开选牌确认，sn=" + _candidateSn + "，cardId=" + cardId);
        }

        // 仅允许明确人工确认的同步调用，且在发送前再次校验房间、候选和原版提交。
        internal bool TryPrepare(SelectCardC2S req, out SelectCardC2S outgoing) {
            outgoing = req;
            if (!_armed) return false;
            try {
                if (!GameLogicManager.hasInstance) return Reject("游戏状态不可用");
                var game = GameLogicManager.inst;
                string reason = Eligibility(game, out var view);
                if (reason.Length != 0 || !ReferenceEquals(view, _view)) return Reject(reason.Length == 0 ? "窗口已变化" : reason);
                if (_cards == null || req == null || req.Info?.Sn != _candidateSn || req.Idx != _selectedIndex ||
                    req.Idx < 0 || req.Idx >= _cards.Length || req.CardIds.Count != _cards.Length || req.TargetPlayerId != 0 || req.SkillId != 0)
                    return Reject("原版请求与已确认选牌不一致");
                for (int i = 0; i < _cards.Length; i++) if (req.CardIds[i] != _cards[i]) return Reject("候选牌内容不一致");
                var self = game.battle.GetSelfPlayerData();
                var original = game.battle.GetPlayerDataById(_originalTarget);
                if (!AlternativeBots(game).Contains(_newTarget)) return Reject("新目标不再符合测试条件");
                var next = game.battle.GetPlayerDataById(_newTarget);
                if (self?.cardContainer == null || original?.cardContainer == null || next?.cardContainer == null)
                    return Reject("手牌状态未就绪");
                var attempt = new Attempt { Sn = _candidateSn, Actor = self.player.Id, OriginalTarget = _originalTarget, NewTarget = _newTarget,
                    CardId = _cards[req.Idx], OriginalCount = original.cardContainer.CardCount, NewCount = next.cardContainer.CardCount,
                    Deadline = DateTime.UtcNow.AddSeconds(20) };
                attempt.LastSnapshot = SnapshotAll(game, attempt);
                outgoing = req.Clone();
                outgoing.TargetPlayerId = attempt.NewTarget;
                if (_includeSkill) outgoing.SkillId = 30802;
                _submittedSn = _candidateSn; _attempt = attempt;
                Log("确认发送一次：sn=" + attempt.Sn + "，原目标=" + attempt.OriginalTarget + "，新目标=" + attempt.NewTarget +
                    "，skill=" + outgoing.SkillId + "，idx=" + outgoing.Idx + "，cardId=" + attempt.CardId);
                Log("提交前状态：" + attempt.LastSnapshot);
                return true;
            } catch (Exception ex) { return Reject(ex.Message); }
        }

        private static bool Reject(string reason) { SdkLog.Warn(Tag, Prefix + "本次测试未发送：" + reason); return false; }

        internal void NoteNormalSubmission(SelectCardC2S req) {
            if (!_enabled || req?.Info == null || req.Info.Sn != _candidateSn) return;
            _submittedSn = _candidateSn;
            if (_attempt != null && _attempt.Sn == _candidateSn) {
                _attempt.NormalLater = true;
                Log("同一选牌序号又出现原版提交（可能是操作超时）；后续手牌变化不能单独归因于测试。");
            } else Log("原版确定：sn=" + _candidateSn + "，目标字段=" + req.TargetPlayerId + "，skill=" + req.SkillId);
            ClosePopup();
        }

        internal void NoteResponse(int request, long sn, bool? accepted, bool retarget) {
            if (request == 5055 && sn == _castSn) _castAccepted = accepted == true;
            if (request != 5403 || !retarget || _attempt == null || _attempt.Sn != sn) return;
            _attempt.Ack = accepted;
            Log("测试响应状态：sn=" + sn + "，" + (accepted == true ? "已收到成功响应帧" : accepted == false ? "已收到错误响应帧" : "未确认响应") + "；仍需核对实际收牌。");
        }

        internal void NoteResult(long actor, int cardId) {
            if (_attempt == null || _attempt.Reported || actor != _attempt.Actor || cardId != _attempt.CardId) return;
            _attempt.ResultSeen = true;
            Log("收到相符的5404：player=" + actor + "，cardId=" + cardId + "；该消息没有目标字段，不能证明收牌者。");
        }

        private static string SnapshotAll(GameLogicManager game, Attempt a) =>
            "原目标[" + Snapshot(game, a.OriginalTarget, a.CardId) + "]；新目标[" + Snapshot(game, a.NewTarget, a.CardId) +
            "]；本人[" + Snapshot(game, a.Actor, a.CardId) + "]";

        private static string Snapshot(GameLogicManager game, long id, int cardId) {
            var player = game.battle?.GetPlayerDataById(id);
            var hand = player?.cardContainer;
            var prop = player?.Property;
            if (hand == null || prop == null) return "状态未就绪";
            string visible = "未知";
            if (hand._HandCards.Count == hand.CardCount) {
                bool allVisible = true;
                int count = 0;
                foreach (var c in hand._HandCards) { if (c.CardId <= 0) allVisible = false; if (c.CardId == cardId) count++; }
                if (allVisible) visible = count.ToString();
            }
            return (EmmaSelectionText.CharacterName(player) ?? "角色") + "，手牌数=" + hand.CardCount + "，可确认同牌数量=" + visible +
                "，HP=" + prop.HP.Value + "，ATK=" + prop.ATK.Value + "，额外移速=" + prop.ExtraMovePoint + "，额外伤害=" + prop.OnHitExtraDamage;
        }

        private static void ObserveHands(GameLogicManager game, DateTime now, Attempt attempt) {
            if (attempt.Reported || now < attempt.NextPoll) return;
            attempt.NextPoll = now.AddMilliseconds(200);
            var original = game.battle?.GetPlayerDataById(attempt.OriginalTarget)?.cardContainer;
            var next = game.battle?.GetPlayerDataById(attempt.NewTarget)?.cardContainer;
            string snapshot = SnapshotAll(game, attempt);
            if (snapshot != attempt.LastSnapshot) {
                Log("状态变化：sn=" + attempt.Sn + "，" + snapshot);
                attempt.LastSnapshot = snapshot;
            }
            if (now >= attempt.Deadline) {
                attempt.Reported = true;
                Log("20秒观察结束：sn=" + attempt.Sn + "，成功响应=" + (attempt.Ack.HasValue ? attempt.Ack.Value.ToString() : "未知") +
                    "，相符5404=" + attempt.ResultSeen + "，原目标手牌数变化=" + (original == null ? "未知" : (original.CardCount - attempt.OriginalCount).ToString()) +
                    "，新目标手牌数变化=" + (next == null ? "未知" : (next.CardCount - attempt.NewCount).ToString()) +
                    "，后续原版提交=" + attempt.NormalLater + "；结合状态与实机表现判断，不自动认定成功。");
            }
        }

        private static void Log(string message) => SdkLog.Info(Tag, Prefix + message);
        private void Block(string reason) { if (_lastBlock == reason) return; _lastBlock = reason; Log("暂不可测试：" + reason); }
        private void ClosePopup() {
            var popup = _popup; _popup = null; _decision = Decision.None;
            try { if (popup != null && !popup.isDisposed) { popup.RemoveFromParent(); popup.Dispose(); } } catch (Exception) { }
        }
        private void Detach() {
            ClosePopup(); var view = _view; _view = null;
            try { if (view != null && !view.isDisposed) view.onClick.RemoveCapture(_capture); } catch (Exception) { }
        }
        internal void Reset() {
            Detach(); _room = null; _roomStart = _castSn = _originalTarget = _candidateSn = _submittedSn = _newTarget = 0;
            _cards = null; _attempt = null; _armed = _includeSkill = _replaying = false; _selectedIndex = -1;
            _lastBlock = null; _observerReady = _castAccepted = false;
        }
    }
}
