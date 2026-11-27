using CesiumLoader.SDK.Mods;
using StarCompanion.Features;
using SceneType = Core.Scene.SceneType;
using UI;
using UnityEngine.SceneManagement;

namespace StarCompanion {
    public sealed class StarCompanionMod : ModBase {
        private CompanionService? _service;
        private bool _gameReady;

        public override string Name => "StarCompanion";
        public override string Version => "0.1.36";
        public override string Description => "可交互的首页动态角色和怪物桌宠。";

        public override void OnInitialize() => _service = new CompanionService(this);
        // SDK 的默认启动门排除 Login；只在本 Mod 内提前注册回调，禁止早期访问未初始化单例。
        private static bool CanAccessGame() {
            if (!Core.Scene.SceneManager.hasInstance || !UIManager.hasInstance) return false;
            SceneType scene = Core.Scene.SceneManager.inst.currentType.Value;
            var panel = UIManager.inst.currentPanel;
            if (scene == SceneType.Login)
                return panel is LoginPanel login && login.UIObject != null && !login.UIObject.isDisposed &&
                    login.ILoginComponent is UILogin_Com_Interaction_CN;
            return scene != SceneType.None && panel != null;
        }
        public override void OnUpdate() {
            if (!_gameReady) {
                try { if (!CanAccessGame()) return; } catch (System.Exception) { return; }
                _gameReady = true;
            }
            _service?.Tick();
            HeroPanelVisibility.Update();
        }
        public override void OnConfigChanged() { if (_gameReady) _service?.ApplyConfigChanges(); }
        private void SceneChanged() {
            if (!_gameReady) return;
            _service?.CancelPortraitPreload();
            _service?.Detach();
        }
        public override void OnSceneLoaded(Scene scene, LoadSceneMode mode) => SceneChanged();
        public override void OnSceneUnloaded(Scene scene) => SceneChanged();
        public override void OnUnload() { if (_gameReady) _service?.Dispose(); _service = null; }
    }
}
