using CesiumLoader.SDK.Manifests;

[assembly: ModManifest(
    "樱羽艾玛选牌显示",
    "1.0.3",
    "Glyceryl6",
    "其他玩家使用樱羽艾玛主动技能选牌时，显示已收到的候选卡牌；选牌结束后自动收起。",
    Permissions = ModPermission.ReadGameState | ModPermission.UI,
    SdkVersion = "4.2.2",
    Platforms = ModPlatform.Windows | ModPlatform.Android)]
