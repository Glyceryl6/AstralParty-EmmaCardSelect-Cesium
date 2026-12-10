#nullable enable
using System.Text.RegularExpressions;
using Core;
using GameLogic;
using UI;

namespace EmmaCardSelect.Features {
    internal static class EmmaSelectionText {
        private const string EmmaName = "樱羽艾玛";

        internal static string? CharacterName(BattlePlayerData? player) {
            if (player?.player?.Hero == null) return null;
            try {
                string name = CharacterHandle.GetCharacterName(player.player.characterConfig.Id, player.characterType);
                if (player.characterType == CharacterType.Monster)
                    name += " (" + player.player.Hero.MonsterIndex + ")";
                return string.IsNullOrWhiteSpace(name) ? null : name;
            } catch (System.Exception) { return null; }
        }

        private static string PlayerColor(BattlePlayerData? player, string fallback) {
            if (player?.player == null || player.player.Slot < 0) return fallback;
            try { return GameConfig.HTMLStringRGB(player.player.Slot); }
            catch (System.Exception) { return fallback; }
        }

        internal static string Title(BattlePlayerData? sender, BattlePlayerData? target) {
            string? targetName = CharacterName(target);
            return Color(CharacterName(sender) ?? EmmaName, PlayerColor(sender, "FF93C4")) +
                (string.IsNullOrWhiteSpace(targetName) ? " 正在选牌" :
                " 在给 " + Color(targetName!, PlayerColor(target, "80D8FF")) + " 选牌");
        }

        internal static string Gift(BattlePlayerData sender, BattlePlayerData target, string cardName, CardType cardType) {
            // 与 BattleCardMessage.GetCardMsg 一致：攻击红、防御蓝、其他绿。
            string cardColor = cardType == CardType.Attack ? "FF0000" :
                cardType == CardType.Defend ? "0099FF" : "00CC00";
            return Color(CharacterName(sender) ?? EmmaName, PlayerColor(sender, "FF93C4")) +
                " 给 " + Color(CharacterName(target) ?? "目标角色", PlayerColor(target, "80D8FF")) +
                " 发了 " + Color(cardName, cardColor);
        }

        private static string Color(string text, string rgb) {
            // 角色和卡牌名称可能已经含有 UBB 格式；先移除格式，避免覆盖本地提示的颜色或插入图片。
            text = Regex.Replace(text, @"\[img(?:=[^\]]*)?\].*?\[/img\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"\[/?(?:color|font|size|b|i|u|strike|sup|sub|align|url|img)(?:=[^\]]*)?\]", "", RegexOptions.IgnoreCase);
            text = text.Replace("[", "［").Replace("]", "］").Replace("\r", " ").Replace("\n", " ");
            return "[color=#" + rgb + "]" + text + "[/color]";
        }
    }

    // 复用原版普通快捷短语的白色背景；不显示发送者头像，不构造任何可发送的聊天协议。
    internal sealed class EmmaGiftMessage : BattleMessage {
        internal EmmaGiftMessage(BattlePlayerData sender, string text)
            : base(sender, text, MessageType.SHORTINFO) {
            ShowSenderAvatar = false;
        }
    }
}
