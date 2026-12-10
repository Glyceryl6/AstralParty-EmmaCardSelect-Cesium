using CesiumLoader.SDK.Manifests;

[assembly: ModManifest(
    "樱羽艾玛选牌显示",
    "1.0.5",
    "Glyceryl6",
    "查看其他玩家使用樱羽艾玛主动技能时的选牌对象和候选牌，并在右侧显示发牌提示。",
    Permissions = ModPermission.ReadGameState | ModPermission.UI | ModPermission.GameActions,
    SdkVersion = "4.2.2",
    Platforms = ModPlatform.Windows | ModPlatform.Android)]
