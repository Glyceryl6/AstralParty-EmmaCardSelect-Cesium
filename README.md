# 樱羽艾玛选牌显示（EmmaCardSelect）

## 简介

针对角色 **樱羽艾玛（308）** 的主动技能。原版只有施放者在自己的客户端能看到选牌窗口（`LoseCardWindow.ShowSelectCard`，动作 ID 5403）。本 Mod 监听服务器的原始动作流，在其他玩家施放该技能时，于本机以**只读**方式显示同一个选牌窗口，方便了解对方正在选择哪些牌。

## 功能

- 非本人施放时，额外显示选牌窗口，并列出服务器下发的候选卡牌。
- 窗口为只读：
  - 不能点击选牌；
  - 确认按钮禁用；
  - 取消原版为该窗口注册的超时自动提交，避免本机误发 `SelectCardC2S`。
- 保险措施：
  - 樱羽艾玛开始执行下一条动作时，自动收起这个只读窗口；
  - 若迟迟没有下一条动作，窗口最多保留 30 秒后自动关闭；
  - 场景切换或 Mod 卸载时立即关闭并清空本次对局记录。
- 不修改游戏数据，也不代替施放者发送任何选牌请求。

## 安装

需要 [CesiumLoader](https://github.com/higashitaniyume/CesiumLoader) 4.2.2 或满足该 SDK 要求的兼容版本。将编译后的 `EmmaCardSelect.dll` 和 `EmmaCardSelect.json` 放入 `AstralParty_ModLoader/mods/EmmaCardSelect/` 并启用。

## 说明

- 只处理动作 ID **5403**；如果游戏后续更换该技能的协议或动作 ID，需要同步更新。
- 窗口依赖游戏原生 `LoseCardWindow`，因此游戏未加载该窗口资源时不会强制创建。
- 目前不使用 Harmony 或任何游戏方法 detour，只通过 SDK 的 `GameEvents.RawAction` 观察并在主线程补显示。
