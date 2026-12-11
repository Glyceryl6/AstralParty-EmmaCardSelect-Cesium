#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using CesiumLoader.SDK.Logging;
using Cysharp.Threading.Tasks;
using FairyGUI;
using GameLogic;
using UI;
using UnityEngine;

namespace EmmaCardSelect.Features {
    /// <summary>独立展示，不使用 LoseCardWindow.ShowSelectCard，也不注册任何操作计时器。</summary>
    internal sealed class RemoteSelectionView : IDisposable {
        private const string Tag = "EmmaCardSelect";
        private GComponent? _root;
        private int[]? _cards;
        private string? _titleText;
        private bool _loading;
        private bool _disposed;
        private bool _markMode;
        private readonly Dictionary<UILoseCard_Button_Large, RemoteCandidateMarkOverlay> _markOverlays =
            new Dictionary<UILoseCard_Button_Large, RemoteCandidateMarkOverlay>();

        internal bool IsMarkActive => _markMode && _root is UILoseCardWindow;

        internal int CountCard(int cardId) {
            if (_cards == null || cardId <= 0) return 1;
            int count = 0;
            foreach (int id in _cards) if (id == cardId) count++;
            return Math.Max(1, count);
        }

        internal bool ContainsCard(UILoseCard_Button_Large card) =>
            card != null && !card.isDisposed && _markOverlays.ContainsKey(card);

        internal bool Show(int[] cards, string titleText) {
            Close();
            if (_disposed || cards == null || cards.Length == 0) return false;
            _cards = (int[])cards.Clone();
            _titleText = titleText;
            try {
                if (TryShowNative(_cards)) {
                    SdkLog.Info(Tag, "只读选牌窗口已使用原版 LoseCard 卡牌界面显示：cards=" + _cards.Length);
                    return true;
                }
                ShowText(_cards);
                SdkLog.Info(Tag, "原版 LoseCard 资源尚未就绪，已显示文字候选列表：cards=" + _cards.Length);
                if (!_loading) LoadNativeAsync().Forget();
                return true;
            } catch (Exception ex) {
                SdkLog.Warn(Tag, "只读选牌窗口创建失败：" + ex.GetType().Name + "：" + ex.Message);
                Close();
                return false;
            }
        }

        // 先给出可读的候选列表，原版资源完成加载后再替换；关闭后不会由异步回调重开。
        private async UniTask LoadNativeAsync() {
            _loading = true;
            try {
                if (UIPackage.GetByName("LoseCard") == null)
                    await UIPackage.AddPackageAsync("LoseCard", string.Empty);
                if (_disposed || _cards == null) return;
                if (TryShowNative(_cards))
                    SdkLog.Info(Tag, "原版 LoseCard 资源已加载，已将文字列表替换为卡牌界面。");
            } catch (Exception ex) {
                SdkLog.Warn(Tag, "原版选牌资源加载失败，保留文字列表：" + ex.Message);
            } finally {
                _loading = false;
            }
        }

        private bool TryShowNative(int[] cards) {
            if (UIPackage.GetByName("LoseCard") == null) return false;
            UILoseCardWindow? view = null;
            try {
                view = UILoseCardWindow.CreateInstance();
                if (view == null || view.type == null || view.list_Card == null || view.txt_CardNum == null) {
                    SdkLog.Warn(Tag, "原版 LoseCard 窗口缺少必要组件，改用文字列表。");
                    view?.Dispose();
                    return false;
                }
                var root = GRoot.inst;
                view.type.selectedIndex = 4;
                view.visible = true;
                view.alpha = 1f;
                view.touchable = false;
                view.opaque = false;
                view.list_Card.visible = true;
                view.list_Card.touchable = false;
                view.txt_CardNum.visible = false;
                view.txt_CardNum.text = string.Empty;
                Disable(view.btn_Lose); Disable(view.btn_Cancel); Disable(view.btn_Bestow);
                Disable(view.btn_Mix); Disable(view.btn_Sure); Disable(view.btn_Select);
                view.SetSize(root.width, root.height);
                view.SetXY(0, 0);
                ConfigureTitle(view, _titleText ?? "樱羽艾玛 正在选牌");
                view.list_Card.itemRenderer = (index, item) => {
                    if (item is UILoseCard_Button_Large button && index >= 0 && index < cards.Length) {
                        button.InitDate(index, new HandCardData(cards[index], index, 0));
                        button.selectedStatus.selectedIndex = 0;
                        button.touchable = false;
                        if (button.com_Card != null) button.com_Card.touchable = false;
                    }
                };
                view.sortingOrder = UIHelper.GetWindowConfig(UIWindowType.LoseCard).Layer;
                root.AddChild(view);
                view.list_Card.numItems = cards.Length;
                ConfigureTitle(view, _titleText ?? "樱羽艾玛正在给队友选牌");
                Replace(view);
                return true;
            } catch (Exception ex) {
                if (view != null) DisposeView(view);
                SdkLog.Warn(Tag, "原版选牌样式无法创建，改用文字列表：" + ex.Message);
                return false;
            }
        }


        // 原版 txt_CardNum 只为“0/1”一类计数预留了很窄的区域。
        // 远端只读标题需要更宽的单行区域，因此保留原位置中心，扩宽、缩小字号并略微下移。
        // 原版 txt_CardNum 的父容器只为“0/1”一类计数预留了窄区域，
        // 扩大原控件仍会被父容器裁切。隐藏原控件，在全屏 view 根节点创建独立标题。
        private static void ConfigureTitle(UILoseCardWindow view, string titleText) {
            var original = view.txt_CardNum;
            Vector2 originalTopLeft;
            try { originalTopLeft = view.GlobalToLocal(original.LocalToGlobal(Vector2.zero)); }
            catch (Exception) { originalTopLeft = new Vector2(original.x, original.y); }

            int originalFontSize = original.textFormat.size;
            int titleFontSize = originalFontSize > 0
                ? Math.Max(20, (int)Math.Round(originalFontSize * 0.85f))
                : 28;
            original.visible = false;
            original.text = string.Empty;

            var title = new GTextField {
                touchable = false,
                UBBEnabled = true,
                autoSize = AutoSizeType.None,
                singleLine = true,
                align = AlignType.Center,
                verticalAlign = VertAlignType.Middle
            };
            var format = original.textFormat;
            format.size = titleFontSize;
            title.textFormat = format;

            float sideMargin = Math.Max(24f, Math.Min(64f, view.width * 0.035f));
            float titleWidth = Math.Max(240f, view.width - sideMargin * 2f);
            float titleHeight = Math.Max(68f, original.height + 36f);
            float preferredY = Math.Max(originalTopLeft.y + 88f, view.height * 0.12f);
            float maxY = Math.Max(0f, view.height - titleHeight - 12f);
            float titleY = Mathf.Clamp(preferredY, 0f, maxY);
            title.SetSize(titleWidth, titleHeight);
            title.SetXY((view.width - titleWidth) * 0.5f, titleY);
            title.text = titleText;
            view.AddChild(title);

            SdkLog.Info(Tag, "选牌标题已改用独立全宽文本：字号=" + originalFontSize + "→" + titleFontSize +
                "，宽度=" + titleWidth + "，Y=" + originalTopLeft.y + "→" + titleY);
        }

        private static void Disable(GButton? button) {
            if (button == null) return;
            button.touchable = false;
            button.visible = false;
        }

        private void ShowText(int[] cards) {
            var root = GRoot.inst;
            var panel = new GComponent { touchable = false, opaque = false };
            try {
                float width = Math.Min(960f, Math.Max(240f, root.width - 48f));
                var lines = new StringBuilder(_titleText ?? "樱羽艾玛 正在选牌").Append('\n');
                foreach (int id in cards) {
                    var config = id.GetCardConfigure();
                    string name = config?.NameID.GetLocal(UIStringType.Card) ?? "卡牌";
                    lines.Append('\n').Append(name);
                }
                float height = Math.Min(root.height - 40f, 76f + cards.Length * 32f);
                panel.SetSize(width, Math.Max(60f, height));
                var bg = new GGraph { touchable = false };
                bg.DrawRect(panel.width, panel.height, 2, new Color(0.83f, 0.71f, 0.42f), new Color(0.10f, 0.13f, 0.19f, 0.94f));
                panel.AddChild(bg);
                var label = new GTextField { touchable = false, UBBEnabled = true };
                var format = label.textFormat;
                format.size = 20;
                format.color = Color.white;
                label.textFormat = format;
                label.autoSize = AutoSizeType.None;
                label.SetSize(panel.width - 32f, panel.height - 24f);
                label.SetXY(16f, 12f);
                label.text = lines.ToString();
                panel.AddChild(label);
                panel.SetXY(Math.Max(0f, (root.width - panel.width) / 2f), Math.Max(0f, root.height * 0.18f));
                panel.sortingOrder = UIHelper.GetWindowConfig(UIWindowType.LoseCard).Layer;
                root.AddChild(panel);
                Replace(panel);
            } catch {
                DisposeView(panel);
                throw;
            }
        }

        private void Replace(GComponent view) {
            ClearMarkOverlays();
            var old = _root;
            _root = view;
            if (old != null) DisposeView(old);
        }

        internal void SetMarkMode(bool active) {
            if (!active) {
                _markMode = false;
                SetViewTouchable(false);
                SetOverlayTouchable(false);
                return;
            }
            if (_cards == null || _root is not UILoseCardWindow view || view.list_Card == null) {
                _markMode = false;
                return;
            }
            _markMode = true;
            SetViewTouchable(true);
            EnsureMarkOverlays(view);
            SetOverlayTouchable(true);
        }

        private void EnsureMarkOverlays(UILoseCardWindow view) {
            var current = new HashSet<UILoseCard_Button_Large>();
            for (int i = 0; i < view.list_Card.numChildren; i++) {
                if (view.list_Card.GetChildAt(i) is not UILoseCard_Button_Large card || card.isDisposed) continue;
                current.Add(card);
                if (!_markOverlays.TryGetValue(card, out var overlay) || overlay.isDisposed) {
                    overlay = new RemoteCandidateMarkOverlay(card, this);
                    _markOverlays[card] = overlay;
                    card.AddChild(overlay);
                }
                if (overlay.parent != card) card.AddChild(overlay);
                overlay.SetSize(card.width, card.height);
                overlay.SetXY(0f, 0f);
            }
            var stale = new List<UILoseCard_Button_Large>();
            foreach (var pair in _markOverlays) {
                if (!current.Contains(pair.Key) || pair.Key.isDisposed || pair.Value.isDisposed)
                    stale.Add(pair.Key);
            }
            foreach (var card in stale) {
                if (!_markOverlays.TryGetValue(card, out var overlay)) continue;
                _markOverlays.Remove(card);
                try { if (!overlay.isDisposed) overlay.Dispose(); }
                catch (Exception) { }
            }
        }

        private void SetViewTouchable(bool active) {
            if (_root is not UILoseCardWindow view) return;
            try {
                view.touchable = active;
                if (view.list_Card == null) return;
                view.list_Card.touchable = active;
                for (int i = 0; i < view.list_Card.numChildren; i++) {
                    if (view.list_Card.GetChildAt(i) is not UILoseCard_Button_Large card) continue;
                    card.touchable = active;
                    if (card.com_Card != null) card.com_Card.touchable = active;
                }
            } catch (Exception) { }
        }

        private void SetOverlayTouchable(bool active) {
            foreach (var overlay in _markOverlays.Values) {
                if (overlay.isDisposed) continue;
                overlay.touchable = active;
                overlay.opaque = active;
            }
        }

        private void ClearMarkOverlays() {
            foreach (var overlay in _markOverlays.Values) {
                try { if (!overlay.isDisposed) overlay.Dispose(); }
                catch (Exception) { }
            }
            _markOverlays.Clear();
            _markMode = false;
        }

        internal void Close() {
            ClearMarkOverlays();
            _cards = null;
            _titleText = null;
            var old = _root;
            _root = null;
            if (old != null) DisposeView(old);
        }

        private static void DisposeView(GComponent view) {
            try {
                if (!view.isDisposed) {
                    view.RemoveFromParent();
                    view.Dispose();
                }
            } catch (Exception) { /* 场景切换可能已销毁控件。 */ }
        }

        public void Dispose() {
            _disposed = true;
            Close();
            // LoseCard 是游戏共享资源包，不能在此卸载。
        }
    }
}
