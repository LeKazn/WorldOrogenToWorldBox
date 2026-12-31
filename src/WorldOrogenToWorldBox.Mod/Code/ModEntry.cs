using System.Runtime.CompilerServices;
using NeoModLoader.api;
using NeoModLoader.ui.prefabs;

namespace WorldOrogenToWorldBox.Mod
{
    /// <summary>
    /// NeoModLoader entry point for WorldOrogenToWorldBox.
    /// Registers LibResolver first and delegates to NoInlining ModBootstrap.Initialize so WorldOrogenCore
    /// is resolved cleanly from lib/ in COMPILED_NEOMOD mode (and transparently in NEOMOD source mode).
    /// </summary>
    public class ModEntry : BasicMod<ModEntry>, ICustomizable
    {
        protected override void OnModLoad()
        {
            LibResolver.Register(GetDeclaration().FolderPath);
            InitializeBootstrap();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void InitializeBootstrap()
        {
            ModBootstrap.Initialize(this, GetDeclaration());
        }

        public void OnInfoOpen(ModHubToolbar bar)
        {
            if (bar == null) return;
            bar.AddText("wo_open_importer_btn", "wo_open_importer", () => ModBootstrap.OpenImporterWindow(), pPrimary: true);
        }
    }
}
