using NeoModLoader.api;
using NeoModLoader.ui.prefabs;

namespace WorldOrogenToWorldBox.Mod
{
    /// <summary>
    /// NeoModLoader entry point for WorldOrogenToWorldBox.
    /// Initializes WorldOrogenToWorldBox from a single self-contained assembly and retries
    /// main-tab button attachment in Start() once the mod GameObject is active.
    /// </summary>
    public class ModEntry : BasicMod<ModEntry>, ICustomizable
    {
        protected override void OnModLoad()
        {
            ModBootstrap.Initialize(this, GetDeclaration());
        }

        private void Start()
        {
            ModBootstrap.EnsureMainTabButton(this);
        }

        public void OnInfoOpen(ModHubToolbar bar)
        {
            if (bar == null) return;
            bar.AddText("wo_open_importer_btn", "wo_open_importer", () => ModBootstrap.OpenImporterWindow(), pPrimary: true);
            bar.AddText("wo_update_mod_btn", "wo_update_mod", () => ModSelfUpdater.TriggerUpdate(this), pPrimary: false);
            bar.AddText("wo_update_dir_btn", "wo_update_dir", () => ModSelfUpdater.PickSourceDirectory(), pPrimary: false);
        }
    }
}
