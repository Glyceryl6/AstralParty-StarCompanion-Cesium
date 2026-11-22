using CesiumLoader.SDK.Manifests;
using CesiumLoader.SDK.Mods;

namespace StarCompanion {
    public static class ModEntry {
        public static void Main() {
            SdkManifest.ExportSidecar();
            ModBase.Run(new StarCompanionMod(), tag: "StarCompanion");
        }
    }
}
