using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using ShopLoader.Shared;
using UnityEngine;

namespace ShopLoader.Core
{
    /// <summary>
    /// Sichert bei jedem Start die Spielstaende samt der Dateien, die Mods daneben ablegen, als ZIP nach
    /// ShopLoader/backups. Laeuft im Hintergrund, damit der Spielstart nicht wartet. Aufbau: Shared/SaveFiles.cs.
    /// </summary>
    internal static class SaveBackup
    {
        private static readonly ILog Log = Logger.For("Backup");

        public static void Run()
        {
            string source = Application.persistentDataPath; // nur im Hauptthread erlaubt
            string root = Path.Combine(Paths.LoaderDir, "backups");
            string config = Paths.ConfigDir;
            new Thread(() => Work(source, root, config)) { IsBackground = true, Name = "ShopLoader-Backup" }.Start();
        }

        private static void Work(string source, string root, string config)
        {
            try
            {
                if (!Directory.Exists(source) || Directory.GetFiles(source, "savedGames_Release*").Length == 0)
                {
                    Log.Info("Keine Spielstaende zum Sichern gefunden");
                    return;
                }
                Directory.CreateDirectory(root);
                foreach (string rest in Directory.GetFiles(root, "*.zip.tmp"))
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(rest) > TimeSpan.FromHours(1)) File.Delete(rest);

                string newest = SaveFiles.Backups(root).FirstOrDefault();
                if (newest != null && File.Exists(newest) && SaveFiles.ReadFingerprint(newest) == SaveFiles.Fingerprint(source))
                {
                    Log.Info("Seit der letzten Sicherung wurde nicht gespeichert, keine neue noetig");
                    return;
                }

                string name = DateTime.Now.ToString(SaveFiles.TimeFormat);
                var watch = Stopwatch.StartNew();
                try
                {
                    string zip = Path.Combine(root, name + ".zip");
                    SaveFiles.CreateZip(source, zip);
                    Log.Info($"Spielstaende gesichert nach {zip} ({new FileInfo(zip).Length / 1024 / 1024} MB, {watch.ElapsedMilliseconds} ms)");
                }
                catch (Exception ex)
                {
                    Log.Warn("Sicherung als ZIP ging nicht, kopiere stattdessen nur die Spielstaende: " + ex.Message);
                    CopyPlain(source, Path.Combine(root, name));
                }
                SaveFiles.Prune(root, null, SaveFiles.ReadKeep(config));
            }
            catch (Exception ex)
            {
                Log.Error("Sicherung der Spielstaende fehlgeschlagen", ex);
            }
        }

        /// <summary>Notloesung im alten Format: Ordner mit den Dateien des Spiels und von SaveGuard.</summary>
        private static void CopyPlain(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string f in Directory.GetFiles(source, "savedGames_Release*")) File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
            string side = Path.Combine(source, "ShopLoader");
            if (!Directory.Exists(side)) return;
            Directory.CreateDirectory(Path.Combine(target, "ShopLoader"));
            foreach (string f in Directory.GetFiles(side, "*.json")) File.Copy(f, Path.Combine(target, "ShopLoader", Path.GetFileName(f)), true);
        }
    }
}
