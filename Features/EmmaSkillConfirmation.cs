#nullable enable
using System;
using CesiumLoader.SDK.Logging;
using Core.Scene;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace EmmaCardSelect.Features {
    /// <summary>拦截本人的艾玛选人界面点击；确认前不执行原版点击，不改变操作计时。</summary>
    internal sealed class EmmaSkillConfirmation {
        private const string Tag = "EmmaCardSelect";
        private UIBattleInfo_Com_Player? _panel;
        private GComponent? _captureArea;
        private GComponent? _popup;
        private UIBattleInfo_Button_PlayerInfo? _targetButton;
        private RoomInfo? _room;
        private long _roomStart, _sn, _targetId;
        private bool _enabled = true;
        private bool _accept, _cancel;
        private bool _replayingClick;
        private bool _warned;
        private readonly EventCallback1 _capture;

        internal EmmaSkillConfirmation() { _capture = CaptureClick; }

        internal void Configure(bool enabled) {
            _enabled = enabled;
            if (!enabled) Reset();
        }

        internal static bool IsLocalEmma(GameLogicManager game) {
            var self = game.battle?.GetSelfPlayerData();
            return game.replay?.Session?.IsReplay != true && game.watch?.PlayerIsWatcher() != true &&
                self?.player?.Hero?.HeroId == 308 && self.characterType == CharacterType.Hero &&
                self.CharacterInst?.skill?.skillId == 30802;
        }

        internal void Tick(GameLogicManager game, RoomInfo room) {
            try {
                if (!_enabled || !IsLocalEmma(game)) { Reset(); return; }
                var panel = game.battle?.battleInfo?.UIObject?.com_BattlePlayer;
                var area = panel?.com_Empty;
                if (!ReferenceEquals(panel, _panel) || !ReferenceEquals(area, _captureArea)) {
                    Reset();
                    if (area == null || area.isDisposed) return;
                    area.onClick.AddCapture(_capture);
                    _panel = panel;
                    _captureArea = area;
                }
                if (_popup == null) return;
                if (_popup.isDisposed || !_popup.onStage || !StillValid(game, room)) {
                    ClosePopup();
                    return;
                }
                if (_cancel) { ClosePopup(); return; }
                if (!_accept) return;
                var target = _targetButton;
                ClosePopup();
                if (target == null) return;
                // 不合成技能请求；交给原版选人按钮的同一套处理。只执行一次，不自动重试。
                _replayingClick = true;
                try { target.onClick.Call(); }
                finally { _replayingClick = false; }
            } catch (Exception ex) {
                ClosePopup();
                if (!_warned) {
                    _warned = true;
                    SdkLog.Warn(Tag, "技能确认处理失败，未自动重试：" + ex.Message);
                }
            }
        }

        private void CaptureClick(EventContext context) {
            if (!_enabled || _replayingClick || !GameLogicManager.hasInstance) return;
            bool intercepted = false;
            try {
                var game = GameLogicManager.inst;
                var room = game.room?.curRoomInfo;
                if (room == null || !IsLocalEmma(game) || game.action.playerAction != PlayerActionEnum.CHOOSETARGET_SKILL ||
                    game.action.CardSN <= 0 || _panel == null || _captureArea == null ||
                    BattleSceneController.inst?.MarkManager?.IsActive == true) return;
                var target = FindPlayerButton(context.initiator);
                if (target == null || !ReferenceEquals(target.parent, _captureArea) || !IsSelectable(target) ||
                    room._finishSn.Contains(game.action.CardSN)) return;
                // FairyGUI 的实际鼠标/触屏点击走 BubbleEvent，捕获阶段停止后不会执行原版选人。
                context.StopPropagation();
                context.PreventDefault();
                intercepted = true;
                if (_popup != null) return;
                _targetButton = target;
                _room = room;
                _roomStart = room.StartTime;
                _sn = game.action.CardSN;
                _targetId = target.PlayerData.player.Id;
                ShowPopup(EmmaSelectionText.CharacterName(target.PlayerData) ?? "所选角色");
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
            var target = _targetButton;
            return _enabled && IsLocalEmma(game) && ReferenceEquals(_room, room) && _roomStart == room.StartTime &&
                game.action.playerAction == PlayerActionEnum.CHOOSETARGET_SKILL && game.action.CardSN == _sn && _sn > 0 &&
                !room._finishSn.Contains(_sn) && _panel != null && !_panel.isDisposed &&
                _captureArea != null && !_captureArea.isDisposed && target != null && IsSelectable(target) &&
                ReferenceEquals(target.parent, _captureArea) && target.PlayerData.player.Id == _targetId;
        }

        private void ShowPopup(string targetName) {
            var root = GRoot.inst;
            if (root == null || root.width < 260 || root.height < 210)
                throw new InvalidOperationException("游戏界面尚未就绪");
            var overlay = new GComponent { opaque = true, touchable = true };
            _popup = overlay; // 任何创建异常均由 ClosePopup 清理
            overlay.SetSize(root.width, root.height);
            overlay.SetXY(0, 0);
            overlay.sortingOrder = UIHelper.GetWindowConfig(UIWindowType.MessageBox).Layer;
            AddRect(overlay, 0, 0, overlay.width, overlay.height, new Color(0, 0, 0, 0.55f), false);
            float w = Math.Min(640f, root.width - 32f);
            float h = Math.Min(260f, root.height - 24f);
            float x = (root.width - w) / 2f, y = (root.height - h) / 2f;
            AddRect(overlay, x, y, w, h, new Color(0.12f, 0.16f, 0.22f, 1f), true);
            AddText(overlay, "确认发动可能性？", x + 12, y + 8, w - 24, 44, 26, Color.white);
            AddText(overlay, "收牌角色：" + targetName + "\n确定后将正式发动技能，不能收回。\n操作倒计时继续。", x + 18, y + 54, w - 36, h - 114, 20, Color.white);
            float bw = (w - 48f) / 2f;
            AddButton(overlay, "返回选人", x + 16, y + h - 52, bw, 38, new Color(0.28f, 0.34f, 0.41f), () => _cancel = true);
            AddButton(overlay, "确认发动", x + 32 + bw, y + h - 52, bw, 38, new Color(0.24f, 0.48f, 0.68f), () => _accept = true);
            root.AddChild(overlay);
        }

        private static void AddRect(GComponent parent, float x, float y, float w, float h, Color color, bool border) {
            var graph = new GGraph { touchable = false };
            graph.DrawRect(w, h, border ? 1 : 0, new Color(0.64f, 0.7f, 0.78f), color);
            graph.SetXY(x, y);
            parent.AddChild(graph);
        }

        private static void AddText(GComponent parent, string text, float x, float y, float w, float h, int size, Color color) {
            var label = new GTextField { touchable = false, autoSize = AutoSizeType.None, align = AlignType.Center, verticalAlign = VertAlignType.Middle };
            var format = label.textFormat;
            format.size = size; format.color = color;
            label.textFormat = format;
            label.SetSize(w, h); label.SetXY(x, y); label.text = text;
            parent.AddChild(label);
        }

        private static void AddButton(GComponent parent, string text, float x, float y, float w, float h, Color color, EventCallback0 click) {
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

        internal void Reset() {
            ClosePopup();
            var area = _captureArea;
            _panel = null; _captureArea = null;
            try { if (area != null && !area.isDisposed) area.onClick.RemoveCapture(_capture); }
            catch (Exception) { }
        }
    }
}
