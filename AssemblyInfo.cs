using CesiumLoader.SDK.Manifests;

[assembly: ModManifest(
    "樱羽艾玛选牌显示",
    "1.0.0",
    "Glyceryl6",
    "其他玩家使用樱羽艾玛（308）主动技能时，在本机只读显示她的选牌窗口，并在她开始行动时自动关闭。",
    Permissions = ModPermission.ReadGameState | ModPermission.UI,
    SdkVersion = "4.2.2",
    Platforms = ModPlatform.Windows | ModPlatform.Android)]
