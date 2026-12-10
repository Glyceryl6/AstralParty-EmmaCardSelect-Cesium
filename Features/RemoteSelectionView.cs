#nullable enable
using System;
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
                view.txt_CardNum.visible = true;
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
        private static void ConfigureTitle(UILoseCardWindow view, string titleText) {
            var title = view.txt_CardNum;
            float originalX = title.x;
            float originalY = title.y;
            float originalWidth = title.width;
            float originalHeight = title.height;
            float originalCenterX = originalX + originalWidth * 0.5f;

            const float sideMargin = 32f;
            // 以原版资源实际字号为基准，只缩小约 15%，而非固定成 20。
            int originalFontSize = title.textFormat.size;
            int titleFontSize = originalFontSize > 0 ? Math.Max(1, (int)Math.Round(originalFontSize * 0.85f)) : 28;
            const float verticalOffset = 24f;
            float availableWidth = Math.Max(120f, view.width - sideMargin * 2f);
            float titleWidth = Math.Min(availableWidth, Math.Max(originalWidth, 800f));
            float titleHeight = Math.Max(originalHeight, titleFontSize + 12f);
            float maxX = Math.Max(sideMargin, view.width - titleWidth - sideMargin);
            float titleX = Mathf.Clamp(originalCenterX - titleWidth * 0.5f, sideMargin, maxX);
            float maxY = Math.Max(0f, view.height - titleHeight - 16f);
            float titleY = Mathf.Clamp(originalY + verticalOffset, 0f, maxY);

            title.UBBEnabled = true;
            title.autoSize = AutoSizeType.None;
            title.singleLine = true;
            title.align = AlignType.Center;
            title.verticalAlign = VertAlignType.Middle;
            title.SetSize(titleWidth, titleHeight);
            title.SetXY(titleX, titleY);

            var format = title.textFormat;
            format.size = titleFontSize;
            title.textFormat = format;
            title.text = titleText;

            SdkLog.Info(Tag, "选牌标题布局已调整：字号=" + originalFontSize + "→" + titleFontSize +
                "，宽度=" + titleWidth + "，Y=" + originalY + "→" + title.y);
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
                float width = Math.Min(520f, Math.Max(100f, root.width - 40f));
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
                panel.SetXY(Math.Max(0f, root.width - panel.width - 20f), Math.Max(0f, (root.height - panel.height) / 2f));
                panel.sortingOrder = UIHelper.GetWindowConfig(UIWindowType.LoseCard).Layer;
                root.AddChild(panel);
                Replace(panel);
            } catch {
                DisposeView(panel);
                throw;
            }
        }

        private void Replace(GComponent view) {
            var old = _root;
            _root = view;
            if (old != null) DisposeView(old);
        }

        internal void Close() {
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
