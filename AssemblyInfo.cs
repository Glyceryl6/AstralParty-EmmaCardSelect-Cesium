using CesiumLoader.SDK.Manifests;

[assembly: ModManifest(
    "樱羽艾玛选牌显示",
    "1.0.6",
    "Glyceryl6",
    "显示樱羽艾玛的选牌对象和候选牌，提供发牌提示，还可自动向队友发送准备发牌的快捷短语。",
    Permissions = ModPermission.ReadGameState | ModPermission.UI | ModPermission.GameActions,
    SdkVersion = "4.2.2",
    Platforms = ModPlatform.Windows | ModPlatform.Android)]
