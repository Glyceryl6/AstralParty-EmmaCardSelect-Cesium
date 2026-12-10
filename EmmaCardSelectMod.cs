using System;
using CesiumLoader.SDK.Configuration;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.Mods;
using EmmaCardSelect.Features;
using UnityEngine.SceneManagement;

namespace EmmaCardSelect {
    public sealed class EmmaCardSelectMod : ModBase {
        private const string AnnounceKey = "chat.announce_prepare_gift";
        private EmmaCardSelectService? _service;
        private ModConfig? _config;

        public override string Name => "EmmaCardSelect";
        public override string Version => "1.0.6";
        public override string Author => "Glyceryl6";
        public override string Description =>
            "显示樱羽艾玛的选牌对象和候选牌，提供发牌提示，还可自动向队友发送准备发牌的快捷短语。";

        public override void OnInitialize() {
            _service = new EmmaCardSelectService();
            try {
                _config = Config ?? ModConfig.ForModId(Name);
                _config.SetDefault(AnnounceKey, false, ConfigDoc.Of(
                    "自己使用樱羽艾玛主动技能选定队友后，自动向队伍发送‘准备给某角色发牌’（默认关闭）",
                    "自己使用櫻羽艾瑪主動技能選定隊友後，自動向隊伍傳送「準備給某角色發牌」（預設關閉）",
                    "Automatically tell teammates who you plan to give a card to when playing Emma (off by default)"));
                _config.SaveIfDirty();
                ReloadConfiguration();
            } catch (Exception ex) {
                SdkLog.Warn(Name, "配置初始化失败，自动发送准备发牌短语保持关闭：" + ex.Message);
            }
        }

        private void ReloadConfiguration() => _service?.Configure(_config?.GetBool(AnnounceKey, false) ?? false);

        public override void OnConfigChanged() => ReloadConfiguration();

        public override void OnUpdate() => _service?.Tick();

        public override void OnSceneLoaded(Scene scene, LoadSceneMode mode) => _service?.Reset();

        public override void OnSceneUnloaded(Scene scene) => _service?.Reset();

        public override void OnUnload() {
            _service?.Dispose();
            _service = null;
            _config = null;
        }
    }
}
