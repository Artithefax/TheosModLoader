using System;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ShopLoader.Core
{
    /// <summary>
    /// Sichert die Spielstaende (savedGames_Release*) bei jedem Start nach ShopLoader/backups/&lt;Zeit&gt;.
    /// Die letzten 10 Sicherungen bleiben erhalten.
    /// </summary>
    internal static class SaveBackup
    {
        private const int Keep = 10;
        private static readonly ILog Log = Logger.For("Backup");

        public static void Run()
        {
            try
            {
                string source = Application.persistentDataPath;
                var files = Directory.GetFiles(source, "savedGames_Release*");
                if (files.Length == 0)
                {
                    Log.Info("Keine Spielstaende zum Sichern gefunden");
                    return;
                }

                string root = Path.Combine(Paths.LoaderDir, "backups");
                string target = Path.Combine(root, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
                Directory.CreateDirectory(target);
                foreach (string f in files)
                {
                    File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
                }
                // Mod-Karten-Dateien (SaveGuard) mitsichern
                string sidecars = Path.Combine(source, "ShopLoader");
                if (Directory.Exists(sidecars))
                {
                    string sideTarget = Path.Combine(target, "ShopLoader");
                    Directory.CreateDirectory(sideTarget);
                    foreach (string f in Directory.GetFiles(sidecars, "*.json"))
                        File.Copy(f, Path.Combine(sideTarget, Path.GetFileName(f)), true);
                }
                Log.Info($"{files.Length} Spielstand-Dateien gesichert nach {target}");

                foreach (var old in new DirectoryInfo(root).GetDirectories().OrderByDescending(d => d.Name).Skip(Keep))
                {
                    old.Delete(true);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Sicherung der Spielstaende fehlgeschlagen", ex);
            }
        }
    }
}
