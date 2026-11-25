using CesiumLoader.SDK.Mods;
using StarCompanion.Features.Companion;
using UnityEngine.SceneManagement;

namespace StarCompanion {
    public sealed class StarCompanionMod : ModBase {
        private CompanionService? _service;

        public override string Name => "StarCompanion";
        public override string Version => "0.1.18";
        public override string Description => "可交互的首页动态角色和怪物桌宠。";

        public override void OnInitialize() => _service = new CompanionService(this);
        public override void OnUpdate() {
            _service?.Tick();
            HeroPanelVisibility.Update();
        }
        public override void OnConfigChanged() => _service?.ApplyConfigChanges();
        public override void OnSceneLoaded(Scene scene, LoadSceneMode mode) => _service?.Detach();
        public override void OnSceneUnloaded(Scene scene) => _service?.Detach();
        public override void OnUnload() { _service?.Dispose(); _service = null; }
    }
}
