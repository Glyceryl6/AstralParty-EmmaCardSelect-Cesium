#nullable enable
using System.Text.RegularExpressions;
using GameLogic;
using UI;

namespace EmmaCardSelect.Features {
    internal static class EmmaSelectionText {
        private const string EmmaName = "樱羽艾玛";
        private const string EmmaColor = "FF93C4";
        private const string TargetColor = "80D8FF";
        private const string CardColor = "FFD46B";

        internal static string? CharacterName(BattlePlayerData? player) {
            if (player?.player?.Hero == null) return null;
            try {
                string name = CharacterHandle.GetCharacterName(player.player.Hero.HeroId, player.characterType);
                return string.IsNullOrWhiteSpace(name) ? null : name;
            } catch (System.Exception) { return null; }
        }

        internal static string Title(string? targetName) => Color(EmmaName, EmmaColor) +
            (string.IsNullOrWhiteSpace(targetName) ? " 正在选牌" : " 在给 " + Color(targetName!, TargetColor) + " 选牌");

        internal static string Gift(string targetName, string cardName) => Color(EmmaName, EmmaColor) +
            " 给 " + Color(targetName, TargetColor) + " 发了 " + Color(cardName, CardColor);

        private static string Color(string text, string rgb) {
            // 角色和卡牌名称可能已经含有 UBB 格式；先移除格式，避免覆盖本地提示的颜色或插入图片。
            text = Regex.Replace(text, @"\[img(?:=[^\]]*)?\].*?\[/img\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[/?(?:color|font|size|b|i|u|strike|sup|sub|align|url|img)(?:=[^\]]*)?\]", "", RegexOptions.IgnoreCase);
            text = text.Replace("[", "［").Replace("]", "］").Replace("\r", " ").Replace("\n", " ");
            return "[color=#" + rgb + "]" + text + "[/color]";
        }
    }

    // 复用原版右侧广播背景；不显示发送者头像，不构造任何可发送的聊天协议。
    internal sealed class EmmaGiftMessage : BattleMessage {
        internal EmmaGiftMessage(BattlePlayerData sender, string text)
            : base(sender, text, MessageType.REFEREE) {
            ShowSenderAvatar = false;
        }
    }
}
