using CesiumLoader.SDK.Mods;
using EmmaCardSelect.Features;
using UnityEngine.SceneManagement;

namespace EmmaCardSelect {
    public sealed class EmmaCardSelectMod : ModBase {
        private EmmaCardSelectService? _service;

        public override string Name => "EmmaCardSelect";
        public override string Version => "1.0.2";
        public override string Author => "Glyceryl6";
        public override string Description =>
            "查看其他玩家使用樱羽艾玛主动技能时已收到的选牌信息，并在选牌结束或她开始行动后自动收起。";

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
