using CesiumLoader.SDK.Manifests;
using CesiumLoader.SDK.Mods;

namespace EmmaCardSelect {
    public static class ModEntry {
        public static void Main() {
            SdkManifest.ExportSidecar();
            ModBase.Run(new EmmaCardSelectMod(), tag: "EmmaCardSelect");
        }
    }
}
