using CesiumLoader.SDK.Mods;
using EmmaCardSelect.Features;
using UnityEngine.SceneManagement;

namespace EmmaCardSelect {
    public sealed class EmmaCardSelectMod : ModBase {
        private EmmaCardSelectService? _service;

        public override string Name => "EmmaCardSelect";
        public override string Version => "1.0.0";
        public override string Author => "Glyceryl6";
        public override string Description =>
            "其他玩家使用樱羽艾玛（308）主动技能时，在本机只读显示她的选牌窗口，并在她开始行动时自动关闭。";

        public override void OnInitialize() {
            _service = new EmmaCardSelectService();
        }

        public override void OnUpdate() => _service?.Tick();

        public override void OnSceneLoaded(Scene scene, LoadSceneMode mode) => _service?.Reset();

        public override void OnSceneUnloaded(Scene scene) => _service?.Reset();

        public override void OnUnload() {
            _service?.Dispose();
            _service = null;
        }
    }
}
