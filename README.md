# 樱羽艾玛选牌显示（EmmaCardSelect）

## 功能

- 当其他玩家使用樱羽艾玛（308）的主动技能时，如果游戏向本机发送了完整、可广播的候选卡牌信息，显示只读选牌窗口。
- 只显示信息，不替其他玩家选牌，不影响自己的原版操作。
- 选牌结束、该角色开始行动、离开对局或超过 30 秒时自动关闭。
- 原版选牌界面资源暂未加载时，先显示文字列表。

如果游戏没有向本机发送候选卡牌、只发送了掩码信息，或动作不允许广播，本 Mod 不会补造或尝试获取这些信息。因此不同客户端看到的内容可能不同。

## 安装

需要 [CesiumLoader](https://github.com/higashitaniyume/CesiumLoader) 4.2.2 或兼容版本。将编译后的 `EmmaCardSelect.dll` 与 `EmmaCardSelect.json` 放入 `AstralParty_ModLoader/mods/EmmaCardSelect/`，然后启用 Mod。

## 遇到问题

如果没有看到选牌窗口，请先确认控制台中有 `EmmaCardSelect` 的初始化日志和对局观察日志，再查看是否有收到 30802 技能广播、5403 选牌动作或相关提示。若其他 Mod 已接管同一回调，本 Mod 不会强行覆盖它，可暂时仅启用本 Mod 进行排查。
