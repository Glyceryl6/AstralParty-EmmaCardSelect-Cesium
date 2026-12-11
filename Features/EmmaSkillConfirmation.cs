#nullable enable
using System;
using CesiumLoader.SDK.Logging;
using Core.Scene;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace EmmaCardSelect.Features {
    /// <summary>正常选人确认；不自动发动技能。</summary>
    internal sealed class EmmaSkillConfirmation {
        private const string Tag = "EmmaCardSelect";
        private UIBattleInfo_Com_Player? _panel;
        private GComponent? _captureArea;
        private GComponent? _popup;
        private UIBattleInfo_Button_PlayerInfo? _targetButton;
        private RoomInfo? _room;
        private long _roomStart, _sn, _targetId;
        private bool _enabled = true, _debug;
        private bool _accept, _cancel;
        private RoomInfo? _stageRoom;
        private long _stageSn;
        private bool _replayingClick;
        private bool _warned;
        private string? _lastBlockedStage;
        private readonly EventCallback1 _capture;

        internal EmmaSkillConfirmation() { _capture = CaptureClick; }

        internal void Configure(bool enabled, bool debug) {
            _enabled = enabled;
            _debug = debug;
            if (!enabled) ClosePopup();
            if (!enabled && !debug) Reset();
        }

        internal static bool IsLocalEmma(GameLogicManager game) {
            var self = game.battle?.GetSelfPlayerData();
            return game.replay?.Session?.IsReplay != true && game.watch?.PlayerIsWatcher() != true &&
                self?.player?.Hero?.HeroId == 308 && self.characterType == CharacterType.Hero &&
                self.CharacterInst?.skill?.skillId == 30802;
        }

        internal void Tick(GameLogicManager game, RoomInfo room) {
            try {
                if ((!_enabled && !_debug) || !IsLocalEmma(game)) {
                    if (_debug && game.action.playerAction == PlayerActionEnum.CHOOSETARGET_SKILL &&
                        game.battle?.GetSelfPlayerData()?.player?.Hero?.HeroId == 308)
                        LogBlockedStage("未确认本人艾玛技能实例或实时对局身份，当前技能=" + game.battle?.GetSelfPlayerData()?.CharacterInst?.skill?.skillId);
                    Reset(); return;
                }
                var panel = game.battle?.battleInfo?.UIObject?.com_BattlePlayer;
                var area = panel?.com_Empty;
                if (!ReferenceEquals(panel, _panel) || !ReferenceEquals(area, _captureArea)) {
                    ClosePopup();
                    DetachCapture();
                    if (area == null || area.isDisposed) {
                        if (game.action.playerAction == PlayerActionEnum.CHOOSETARGET_SKILL) LogBlockedStage("选人界面尚未就绪");
                        return;
                    }
                    area.onClick.AddCapture(_capture);
                    _panel = panel;
                    _captureArea = area;
                    if (_debug) SdkLog.Info(Tag, "[技能测试] 已连接选人界面。");
                }
                if (!IsSelectionActive(game, room)) {
                    if (game.action.playerAction == PlayerActionEnum.CHOOSETARGET_SKILL)
                        LogBlockedStage("选人状态未就绪：sn=" + game.action.CardSN + "，选人按钮状态=" + _panel?.showCancelBtn?.selectedIndex);
                    else _lastBlockedStage = null;
                    ClosePopup();
                    _stageRoom = null; _stageSn = 0;
                    return;
                }
                _lastBlockedStage = null;
                long sn = game.action.CardSN;
                if (!ReferenceEquals(_stageRoom, room) || _stageSn != sn) {
                    _stageRoom = room; _stageSn = sn;
                    if (_debug) SdkLog.Info(Tag, "[技能测试] 进入艾玛选人阶段，sn=" + sn + "，尚未发动技能。");
                }
                if (_popup == null) return;
                if (_popup.isDisposed || !_popup.onStage || !StillValid(game, room)) {
                    if (_debug) SdkLog.Info(Tag, "[技能测试] 操作已失效，关闭弹窗，不发送请求。");
                    ClosePopup(); return;
                }
                if (_cancel) { ClosePopup(); return; }
                if (!_accept) return;
                var target = _targetButton;
                ClosePopup();
                if (target == null) return;
                _replayingClick = true;
                try { target.onClick.Call(); }
                finally { _replayingClick = false; }
            } catch (Exception ex) {
                ClosePopup();
                if (!_warned) {
                    _warned = true;
                    SdkLog.Warn(Tag, "技能确认处理失败，未自动重试：" + ex.GetType().Name + "：" + ex.Message);
                }
            }
        }

        private void LogBlockedStage(string reason) {
            if (!_debug || _lastBlockedStage == reason) return;
            _lastBlockedStage = reason;
            SdkLog.Info(Tag, "[技能测试] 选人状态：" + reason);
        }

        private bool IsSelectionActive(GameLogicManager game, RoomInfo room) =>
            game.action.playerAction == PlayerActionEnum.CHOOSETARGET_SKILL && game.action.CardSN > 0 &&
            !room._finishSn.Contains(game.action.CardSN) && _panel != null && !_panel.isDisposed && _panel.onStage &&
            _panel.showCancelBtn?.selectedIndex == 1 && _captureArea != null && !_captureArea.isDisposed &&
            BattleSceneController.inst?.MarkManager?.IsActive != true;

        private void BeginPopup(RoomInfo room, long sn) {
            _room = room; _roomStart = room.StartTime; _sn = sn;
        }

        private void CaptureClick(EventContext context) {
            if ((!_enabled && !_debug) || _replayingClick || !GameLogicManager.hasInstance) return;
            bool intercepted = false;
            try {
                var game = GameLogicManager.inst;
                var room = game.room?.curRoomInfo;
                if (room == null || !IsLocalEmma(game) || !IsSelectionActive(game, room)) return;
                var target = FindPlayerButton(context.initiator);
                if (target == null || !ReferenceEquals(target.parent, _captureArea) || !IsSelectable(target) ||
                    room._finishSn.Contains(game.action.CardSN)) return;
                if (_popup == null && !_enabled) return;
                // FairyGUI 的实际鼠标/触屏点击走 BubbleEvent，捕获阶段停止后不会执行原版选人。
                context.StopPropagation();
                context.PreventDefault();
                intercepted = true;
                if (_popup != null) return;
                _targetButton = target;
                BeginPopup(room, game.action.CardSN);
                _targetId = target.PlayerData.player.Id;
                ShowPopup("确认发动可能性？", "收牌角色：" + (EmmaSelectionText.CharacterName(target.PlayerData) ?? "所选角色") +
                    "\n确定后将正式发动技能，不能收回。", "确认发动", "返回选人");
                if (_debug) SdkLog.Info(Tag, "[技能测试] 已打开目标确认弹窗，sn=" + _sn);
            } catch (Exception ex) {
                // 已拦截的点击即使弹窗创建失败也不放行，不在异常中发动技能。
                ClosePopup();
                if (!_warned) {
                    _warned = true;
                    SdkLog.Warn(Tag, "技能确认弹窗不可用" + (intercepted ? "，本次点击未发送" : "") + "：" + ex.Message);
                }
            }
        }

        private static UIBattleInfo_Button_PlayerInfo? FindPlayerButton(object? initiator) {
            if (initiator is DisplayObject display) {
                for (DisplayObject? item = display; item != null; item = item.parent) {
                    if (item.gOwner is UIBattleInfo_Button_PlayerInfo button) return button;
                }
            } else if (initiator is GObject obj) {
                for (GObject? item = obj; item != null; item = item.parent) {
                    if (item is UIBattleInfo_Button_PlayerInfo button) return button;
                }
            }
            return null;
        }

        private static bool IsSelectable(UIBattleInfo_Button_PlayerInfo target) =>
            !target.isDisposed && target.onStage && target.visible && target.touchable &&
            target.PlayerData?.player != null && target.PlayerData.characterType != CharacterType.Monster &&
            target.PlayerData.Property.HP.Value != 0;

        private bool StillValid(GameLogicManager game, RoomInfo room) {
            if (!IsLocalEmma(game) || !ReferenceEquals(_room, room) || _roomStart != room.StartTime ||
                !IsSelectionActive(game, room) || game.action.CardSN != _sn) return false;
            var target = _targetButton;
            return _enabled && target != null && IsSelectable(target) &&
                ReferenceEquals(target.parent, _captureArea) && target.PlayerData.player.Id == _targetId;
        }

        private void ShowPopup(string title, string content, string accept, string cancel) {
            var root = GRoot.inst;
            if (root == null || root.width < 260 || root.height < 210)
                throw new InvalidOperationException("游戏界面尚未就绪");
            var overlay = new GComponent { opaque = true, touchable = true };
            _popup = overlay;
            overlay.SetSize(root.width, root.height);
            overlay.SetXY(0, 0);
            // 在已有游戏界面之上，但不使用全局 MessageBox 队列，以便超时立即清理自己的弹窗。
            int layer = UIHelper.GetWindowConfig(UIWindowType.MessageBox)?.Layer ?? 0;
            for (int i = 0; i < root.numChildren; i++) layer = Math.Max(layer, root.GetChildAt(i).sortingOrder);
            overlay.sortingOrder = layer < int.MaxValue ? layer + 1 : layer;
            AddRect(overlay, 0, 0, overlay.width, overlay.height, new Color(0, 0, 0, 0.55f), false);
            float w = Math.Min(720f, root.width - 32f);
            float h = Math.Min(300f, root.height - 24f);
            float x = (root.width - w) / 2f, y = (root.height - h) / 2f;
            AddRect(overlay, x, y, w, h, new Color(0.12f, 0.16f, 0.22f, 1f), true);
            AddText(overlay, title, x + 12, y + 8, w - 24, 44, 26, Color.white);
            AddText(overlay, content + "\n操作倒计时继续。", x + 18, y + 54, w - 36, h - 114, 20, Color.white);
            int count = 2;
            float bw = (w - 32f - 12f * (count - 1)) / count;
            AddButton(overlay, cancel, x + 16, y + h - 52, bw, 38, new Color(0.28f, 0.34f, 0.41f), () => _cancel = true);
            AddButton(overlay, accept, x + 28 + bw, y + h - 52, bw, 38, new Color(0.24f, 0.48f, 0.68f), () => _accept = true);
            root.AddChild(overlay);
        }

        internal static void AddRect(GComponent parent, float x, float y, float w, float h, Color color, bool border) {
            var graph = new GGraph { touchable = false };
            graph.DrawRect(w, h, border ? 1 : 0, new Color(0.64f, 0.7f, 0.78f), color);
            graph.SetXY(x, y);
            parent.AddChild(graph);
        }

        internal static void AddText(GComponent parent, string text, float x, float y, float w, float h, int size, Color color) {
            var label = new GTextField { touchable = false, autoSize = AutoSizeType.None, singleLine = false, align = AlignType.Center, verticalAlign = VertAlignType.Middle };
            var format = label.textFormat;
            format.size = size; format.color = color;
            label.textFormat = format;
            label.SetSize(w, h); label.SetXY(x, y); label.text = text;
            parent.AddChild(label);
        }

        internal static void AddButton(GComponent parent, string text, float x, float y, float w, float h, Color color, EventCallback0 click) {
            var button = new GComponent { opaque = true, touchable = true };
            button.SetSize(w, h); button.SetXY(x, y);
            AddRect(button, 0, 0, w, h, color, true);
            AddText(button, text, 0, 0, w, h, 20, Color.white);
            button.onClick.Add(click);
            parent.AddChild(button);
        }

        private void ClosePopup() {
            var popup = _popup;
            _popup = null;
            _targetButton = null;
            _room = null;
            _roomStart = _sn = _targetId = 0;
            _accept = _cancel = false;
            try { if (popup != null && !popup.isDisposed) { popup.RemoveFromParent(); popup.Dispose(); } }
            catch (Exception) { }
        }

        private void DetachCapture() {
            var area = _captureArea;
            _panel = null; _captureArea = null;
            try { if (area != null && !area.isDisposed) area.onClick.RemoveCapture(_capture); }
            catch (Exception) { }
        }

        internal void Reset() {
            ClosePopup();
            DetachCapture();
            _stageRoom = null; _stageSn = 0;
        }
    }
}
