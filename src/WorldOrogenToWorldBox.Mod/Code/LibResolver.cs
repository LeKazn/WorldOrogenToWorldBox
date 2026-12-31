using System;
using System.IO;
using System.Reflection;

namespace WorldOrogenToWorldBox.Mod
{
    /// <summary>
    /// Resolves companion assemblies from &lt;ModFolder&gt;/lib/ so NeoModLoader never treats
    /// WorldOrogenCore.dll as a separate mod at the root folder.
    /// IMPORTANT: Keep this class free of any references to WorldOrogenCore types so JIT
    /// runs Register() before attempting to resolve WorldOrogenCore.
    /// </summary>
    public static class LibResolver
    {
        private static bool _registered;
        private static string _libDirectory;

        public static void Register(string modFolderPath)
        {
            if (_registered) return;
            if (string.IsNullOrEmpty(modFolderPath)) return;

            _libDirectory = Path.Combine(modFolderPath, "lib");
            _registered = true;

            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                if (string.IsNullOrEmpty(_libDirectory) || !Directory.Exists(_libDirectory))
                    return null;

                var requestedName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(requestedName))
                    return null;

                string candidate = Path.Combine(_libDirectory, requestedName + ".dll");
                if (!File.Exists(candidate))
                    return null;

                try
                {
                    return Assembly.LoadFrom(candidate);
                }
                catch
                {
                    byte[] bytes = File.ReadAllBytes(candidate);
                    return Assembly.Load(bytes);
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
