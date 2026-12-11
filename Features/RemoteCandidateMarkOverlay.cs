#nullable enable
using System;
using Core.Mark;
using CesiumLoader.SDK.Logging;
using Cysharp.Threading.Tasks;
using FairyGUI;
using GameLogic;
using Tools;
using UI;
using UnityEngine;

namespace EmmaCardSelect.Features {
    /// <summary>
    /// 队友选牌只读界面中的候选牌也不是 IMarkTarget。测试性地给这些牌
    /// 附加同样的透明标记覆盖层：标记模式和预览仍走原版，发送者仍是本机玩家。
    /// </summary>
    internal sealed class RemoteCandidateMarkOverlay : GComponent, IMarkTarget {
        private const string Tag = "EmmaCardSelect";
        private const int HoverEffectId = 69;
        private readonly UILoseCard_Button_Large _card;
        private readonly RemoteSelectionView _owner;
        private bool _hovering;

        internal RemoteCandidateMarkOverlay(UILoseCard_Button_Large card, RemoteSelectionView owner) {
            _card = card;
            _owner = owner;
            name = "EmmaCardSelect_RemoteCandidateMarkOverlay";
            opaque = false;
            touchable = false;
            visible = true;
            onClick.Add(StopClick);
            onTouchBegin.Add(StopClick);
            onTouchEnd.Add(StopClick);
            SetSize(card.width, card.height);
            SetXY(0f, 0f);
        }

        public bool HoverWait => false;
        public bool CanMapToolTrigger() => false;

        public void OnMarkHoverEnter() {
            if (!IsCandidateCard()) return;
            ShowHover();
            int count = _owner.CountCard(CardId);
            string? message = BattleCardMessage.GetCardMsg(CardId, count);
            if (!string.IsNullOrEmpty(message))
                GameLogicManager.inst.communicate?.MarkSignal?.ShowPreview?.Dispatch(message!);
        }

        public void OnMarkHoverExit() => HideHover();

        public void OnMarkSelected() {
            HideHover();
            if (!IsCandidateCard()) return;
            int count = _owner.CountCard(CardId);
            if (count <= 0) return;
            try {
                BattlePlayerData? self = GameLogicManager.inst.battle?.GetSelfPlayerData();
                if (self == null) return;
                var message = new BattleCardMessage(self, CardId, count);
                if (string.IsNullOrEmpty(message.shortInfo) || string.IsNullOrEmpty(message.SendMsg)) return;
                int markId = BattleCardMessage.GetMarkIdByCardCount(count);
                // 测试服务器是否接受本机标记队友的候选牌；保留原版聊天冷却。
                GameLogicManager.inst.communicate?.RequestSendMessageC2S(message, markId);
                SdkLog.Info(Tag, "已标记队友候选牌：card=" + CardId + "，count=" + count + "，mark=" + markId);
            } catch (Exception ex) {
                SdkLog.Warn(Tag, "队友候选牌标记发送失败：" + ex.Message);
            }
        }

        public void TriggerHoverConfirmed() { }

        public Vector2 GetPosition() => _card.LocalToGlobal(Vector2.zero);

        private int CardId => _card.handCardData?.CardId ?? 0;

        private bool IsCandidateCard() {
            if (_card == null || _card.isDisposed || !_owner.IsMarkActive || !_owner.ContainsCard(_card)) return false;
            if (!GameLogicManager.hasInstance) return false;
            GameLogicManager game = GameLogicManager.inst;
            if (game.replay?.Session?.IsReplay == true || game.watch?.PlayerIsWatcher() == true) return false;
            return game.battle?.GetSelfPlayerData() != null;
        }

        private void ShowHover() {
            if (_hovering) return;
            if (_card.com_Card is not UICom_Card card || card.graph_Hover == null) return;
            _hovering = true;
            try {
                SimpleSingletonProvider<GameObjectManager>.inst
                    .ShowEffectInUI(HoverEffectId.GetEffectDataConfigure().EffectName, card.graph_Hover, 100f)
                    .Forget();
            } catch (Exception) { }
            card.graph_Hover.visible = true;
        }

        private void HideHover() {
            if (!_hovering) return;
            _hovering = false;
            if (_card == null || _card.isDisposed || _card.com_Card is not UICom_Card card ||
                card.graph_Hover == null) return;
            try { SimpleSingletonProvider<GameObjectManager>.inst.Stop(card.graph_Hover); }
            catch (Exception) { }
            card.graph_Hover.visible = false;
        }

        private static void StopClick(EventContext context) => context.StopPropagation();
    }
}
