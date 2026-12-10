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
    /// 原版候选牌按钮（UILoseCard_Button_Large）没有实现 IMarkTarget，
    /// 因此标记模式下既不会高亮，也不会显示快捷短语预览。
    /// 这个透明覆盖层只在标记模式中接管鼠标命中，并复用原版
    /// BattleCardMessage/效果 69/MarkSignal.ShowPreview 的交互。
    /// </summary>
    internal sealed class CandidateMarkOverlay : GComponent, IMarkTarget {
        private const string Tag = "EmmaCardSelect";
        private const int HoverEffectId = 69;
        private readonly UILoseCard_Button_Large _card;
        private bool _hovering;

        internal CandidateMarkOverlay(UILoseCard_Button_Large card) {
            _card = card;
            name = "EmmaCardSelect_CandidateMarkOverlay";
            // 空 GComponent 只有 opaque 才参与命中；touchable/opaque 由服务在标记模式中切换。
            opaque = false;
            touchable = false;
            visible = true;
            onClick.Add(StopClick);
            onTouchBegin.Add(StopClick);
            onTouchEnd.Add(StopClick);
            SetSize(card.width, card.height);
            SetXY(0f, 0f);
        }

        private static void StopClick(EventContext context) {
            context.StopPropagation();
        }

        public bool HoverWait => false;

        public bool CanMapToolTrigger() => false;

        public void OnMarkHoverEnter() {
            if (!IsCandidateCard()) return;
            ShowHover();
            int count = CandidateCount;
            string? message = BattleCardMessage.GetCardMsg(CardId, count);
            if (!string.IsNullOrEmpty(message))
                GameLogicManager.inst.communicate?.MarkSignal?.ShowPreview?.Dispatch(message!);
        }

        public void OnMarkHoverExit() {
            HideHover();
        }

        public void OnMarkSelected() {
            HideHover();
            if (!IsCandidateCard()) return;
            int count = CandidateCount;
            if (count <= 0) return;
            try {
                BattlePlayerData? self = GameLogicManager.inst.battle?.GetSelfPlayerData();
                if (self == null) return;
                var message = new BattleCardMessage(self, CardId, count);
                if (string.IsNullOrEmpty(message.shortInfo) || string.IsNullOrEmpty(message.SendMsg)) return;
                int markId = BattleCardMessage.GetMarkIdByCardCount(count);
                // 与原版手牌标记一致：保留聊天冷却，只发送本次候选牌数量，不叠加已有手牌。
                GameLogicManager.inst.communicate?.RequestSendMessageC2S(message, markId);
                SdkLog.Info(Tag, "已标记候选牌：card=" + CardId + "，count=" + count + "，mark=" + markId);
            } catch (Exception ex) {
                SdkLog.Warn(Tag, "候选牌标记发送失败：" + ex.Message);
            }
        }

        public void TriggerHoverConfirmed() { }

        public Vector2 GetPosition() => _card.LocalToGlobal(Vector2.zero);

        private int CardId => _card.handCardData?.CardId ?? 0;

        // 只数候选牌列表里的同名牌，绝不读取 self.cardContainer 的手牌数量。
        private int CandidateCount {
            get {
                int id = CardId;
                if (id <= 0) return 1;
                GList? list = null;
                for (GObject? parent = _card.parent; parent != null; parent = parent.parent) {
                    if (parent is GList candidate) {
                        list = candidate;
                        break;
                    }
                }
                if (list == null) return 1;
                int count = 0;
                for (int i = 0; i < list.numChildren; i++) {
                    if (list.GetChildAt(i) is UILoseCard_Button_Large card && !card.isDisposed &&
                        card.handCardData?.CardId == id) count++;
                }
                return Math.Max(1, count);
            }
        }

        private bool IsCandidateCard() {
            if (_card == null || _card.isDisposed) return false;
            if (!GameLogicManager.hasInstance) return false;
            GameLogicManager game = GameLogicManager.inst;
            if (game.replay?.Session?.IsReplay == true || game.watch?.PlayerIsWatcher() == true) return false;
            BattlePlayerData? self = game.battle?.GetSelfPlayerData();
            if (self?.player?.Hero?.HeroId != 308) return false;

            UILoseCardWindow? window = null;
            for (GObject? parent = _card.parent; parent != null; parent = parent.parent) {
                if (parent is UILoseCardWindow candidate) {
                    window = candidate;
                    break;
                }
            }
            return window?.type?.selectedIndex == 4 && window.list_Card != null;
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
    }
}
