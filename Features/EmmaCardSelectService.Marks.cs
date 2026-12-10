#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using CesiumLoader.SDK.Logging;
using Core.Scene;
using GameLogic;
using UI;

namespace EmmaCardSelect.Features {
    internal sealed partial class EmmaCardSelectService {
        private const BindingFlags MarkPrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Dictionary<UILoseCard_Button_Large, CandidateMarkOverlay> _markOverlays =
            new Dictionary<UILoseCard_Button_Large, CandidateMarkOverlay>();
        private FieldInfo? _cachedLoseCardField;
        private bool _markOverlayLogged;

        /// <summary>
        /// 原生候选牌列表没有 IMarkTarget；给每个候选牌挂一个透明覆盖层，
        /// 标记模式激活时由覆盖层接管命中，从而复用原版的悬停高亮和快捷短语预览。
        /// </summary>
        private void SyncCandidateMarkOverlays(GameLogicManager game) {
            if (!UIManager.hasInstance) {
                ClearCandidateMarkOverlays();
                return;
            }
            BattlePlayerData? self = game.battle?.GetSelfPlayerData();
            if (self?.player?.Hero?.HeroId != HeroId || IsReplay(game) ||
                game.watch?.PlayerIsWatcher() == true) {
                ClearCandidateMarkOverlays();
                return;
            }

            UILoseCardWindow? view = null;
            foreach (var window in UIManager.inst.propUpWindows) {
                if (window is LoseCardWindow lose && lose.isShowing &&
                    lose.contentPane is UILoseCardWindow candidate &&
                    candidate.type != null && candidate.type.selectedIndex == 4 &&
                    candidate.list_Card != null) {
                    view = candidate;
                    break;
                }
            }
            if (view == null) {
                _cachedLoseCardField ??= typeof(UIManager).GetField("_cacheCardWindow", MarkPrivateInstance);
                if (_cachedLoseCardField?.GetValue(UIManager.inst) is LoseCardWindow cached &&
                    cached.isShowing && cached.contentPane is UILoseCardWindow cachedView &&
                    cachedView.type != null && cachedView.type.selectedIndex == 4 &&
                    cachedView.list_Card != null) {
                    view = cachedView;
                }
            }
            if (view == null) {
                ClearCandidateMarkOverlays();
                return;
            }

            bool markActive = false;
            try { markActive = BattleSceneController.inst?.MarkManager?.IsActive == true; }
            catch (Exception) { }

            var current = new HashSet<UILoseCard_Button_Large>();
            for (int i = 0; i < view.list_Card.numChildren; i++) {
                if (view.list_Card.GetChildAt(i) is not UILoseCard_Button_Large card || card.isDisposed) continue;
                current.Add(card);
                if (!_markOverlays.TryGetValue(card, out var overlay) || overlay.isDisposed) {
                    overlay = new CandidateMarkOverlay(card);
                    _markOverlays[card] = overlay;
                    card.AddChild(overlay);
                    if (!_markOverlayLogged) {
                        _markOverlayLogged = true;
                        SdkLog.Info(Tag, "候选牌标记覆盖层已创建；进入标记模式后悬停候选牌即可预览/发送。");
                    }
                }
                if (overlay.parent != card) card.AddChild(overlay);
                overlay.SetSize(card.width, card.height);
                overlay.SetXY(0f, 0f);
                overlay.touchable = markActive;
                overlay.opaque = markActive;
            }

            var stale = new List<UILoseCard_Button_Large>();
            foreach (var pair in _markOverlays) {
                if (!current.Contains(pair.Key) || pair.Key.isDisposed || pair.Value.isDisposed)
                    stale.Add(pair.Key);
            }
            foreach (var card in stale) {
                if (_markOverlays.TryGetValue(card, out var overlay)) {
                    _markOverlays.Remove(card);
                    try { if (!overlay.isDisposed) overlay.Dispose(); }
                    catch (Exception) { }
                }
            }
        }

        private void ClearCandidateMarkOverlays() {
            foreach (var overlay in _markOverlays.Values) {
                try { if (!overlay.isDisposed) overlay.Dispose(); }
                catch (Exception) { }
            }
            _markOverlays.Clear();
            _markOverlayLogged = false;
        }
    }
}
