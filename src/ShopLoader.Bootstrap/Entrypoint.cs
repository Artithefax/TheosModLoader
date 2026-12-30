using System;
using System.IO;
using System.Reflection;

namespace Doorstop
{
    /// <summary>
    /// Einstiegspunkt fuer Unity Doorstop. Doorstop ruft Start() auf, bevor das Spiel
    /// Assembly-CSharp laedt. Hier darf noch nichts aus UnityEngine benutzt werden.
    /// </summary>
    public static class Entrypoint
    {
        private static string _coreDir;

        public static void Start()
        {
            string gameDir = null;
            try
            {
                string invokePath = Environment.GetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH");
                string processPath = Environment.GetEnvironmentVariable("DOORSTOP_PROCESS_PATH");

                _coreDir = !string.IsNullOrEmpty(invokePath)
                    ? Path.GetDirectoryName(Path.GetFullPath(invokePath))
                    : Path.GetDirectoryName(typeof(Entrypoint).Assembly.Location);

                gameDir = !string.IsNullOrEmpty(processPath)
                    ? Path.GetDirectoryName(Path.GetFullPath(processPath))
                    : Directory.GetParent(Directory.GetParent(_coreDir).FullName).FullName;

                AppDomain.CurrentDomain.AssemblyResolve += ResolveFromCoreDir;

                // BepInEx (falls vom Manager installiert) zuerst starten: Es muss vor dem Spiel
                // Assemblies patchen und bringt sein eigenes 0Harmony mit, das wir dann mitbenutzen.
                StartBepInEx(gameDir);

                Assembly core = Assembly.LoadFrom(Path.Combine(_coreDir, "ShopLoader.Core.dll"));
                Type entry = core.GetType("ShopLoader.Core.LoaderEntry", true);
                MethodInfo start = entry.GetMethod("Start", BindingFlags.Public | BindingFlags.Static);
                start.Invoke(null, new object[] { gameDir });
            }
            catch (Exception ex)
            {
                // Letzte Rettung: Fehler in eine Datei schreiben, das Spiel soll trotzdem starten.
                try
                {
                    string dir = gameDir ?? Environment.CurrentDirectory;
                    File.WriteAllText(Path.Combine(dir, "ShopLoader_bootstrap_error.log"), ex.ToString());
                }
                catch
                {
                    // ignorieren
                }
            }
        }

        /// <summary>
        /// Startet BepInEx 5 (BepInEx\core\BepInEx.Preloader.dll), wenn es installiert ist und nicht
        /// mit ShopLoader\bepinex.disabled abgeschaltet wurde. BepInEx erwartet die Doorstop-Variablen
        /// so, als haette Doorstop es selbst aufgerufen.
        /// </summary>
        private static void StartBepInEx(string gameDir)
        {
            string preloader = Path.Combine(gameDir, "BepInEx", "core", "BepInEx.Preloader.dll");
            if (!File.Exists(preloader) || File.Exists(Path.Combine(gameDir, "ShopLoader", "bepinex.disabled"))) return;

            string ownInvoke = Environment.GetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH");
            try
            {
                Environment.SetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH", preloader);
                Assembly asm = Assembly.LoadFrom(preloader);
                Type entry = asm.GetType("Doorstop.Entrypoint", false);
                MethodInfo start = entry?.GetMethod("Start", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (start == null)
                {
                    WriteError(gameDir, "ShopLoader_bepinex_error.log",
                        "BepInEx.Preloader.dll hat keinen Doorstop-4-Einstieg. Benoetigt wird BepInEx 5.4.22 oder neuer.");
                    return;
                }
                start.Invoke(null, null);
            }
            catch (Exception ex)
            {
                WriteError(gameDir, "ShopLoader_bepinex_error.log", ex.ToString());
            }
            finally
            {
                Environment.SetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH", ownInvoke);
            }
        }

        private static void WriteError(string dir, string file, string text)
        {
            try { File.WriteAllText(Path.Combine(dir ?? Environment.CurrentDirectory, file), text); }
            catch { /* ignorieren */ }
        }

        private static Assembly ResolveFromCoreDir(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            // Ist schon ein Assembly dieses Namens geladen (z. B. 0Harmony von BepInEx), dieses nehmen,
            // damit nicht zwei Harmony-Kopien dieselben Methoden patchen.
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.GetName().Name == name) return loaded;
            }
            // 0Harmony liegt in core\lib, damit Mono es nicht von selbst neben ShopLoader.Core findet
            // und eine von BepInEx geladene Kopie Vorrang hat.
            foreach (string dir in new[] { _coreDir, Path.Combine(_coreDir, "lib") })
            {
                string candidate = Path.Combine(dir, name + ".dll");
                if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);
            }
            return null;
        }
    }
}
