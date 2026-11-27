using CesiumLoader.SDK.Manifests;
using CesiumLoader.SDK.Mods;

namespace StarCompanion {
    public static class ModEntry {
        public static void Main() {
            SdkManifest.ExportSidecar();
            // 仅此 Mod 提前注册生命周期；实际游戏访问由 OnUpdate 的登录页就绪判断保护。
            ModBase.Run(new StarCompanionMod(), delayMs: 0, tag: "StarCompanion");
        }
    }
}
