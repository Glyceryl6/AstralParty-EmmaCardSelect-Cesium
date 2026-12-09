using CesiumLoader.SDK.Manifests;

[assembly: ModManifest(
    "樱羽艾玛选牌显示",
    "1.0.1",
    "Glyceryl6",
    "查看其他玩家使用樱羽艾玛主动技能时已收到的选牌信息，并在选牌结束或她开始行动后自动收起。",
    Permissions = ModPermission.ReadGameState | ModPermission.UI,
    SdkVersion = "4.2.2",
    Platforms = ModPlatform.Windows | ModPlatform.Android)]
