using CesiumLoader.SDK.Manifests;

[assembly: ModManifest(
    "樱羽艾玛选牌显示",
    "1.4.1",
    "Glyceryl6",
    "显示樱羽艾玛的选牌对象和候选牌，支持回放、自己/队友候选牌标记、发牌提示与候选牌快捷短语，支持技能发动确认。",
    Permissions = ModPermission.ReadGameState | ModPermission.UI | ModPermission.GameActions,
    SdkVersion = "4.2.2",
    Platforms = ModPlatform.Windows | ModPlatform.Android)]
