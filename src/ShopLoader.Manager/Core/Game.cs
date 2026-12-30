using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ShopLoader.Manager.Core
{
    /// <summary>Spielordner finden und Grundinfos zum Spiel.</summary>
    public static class Game
    {
        public const string FolderName = "TCG Card Shop Simulator";
        public const string ExeName = "Card Shop Simulator.exe";
        public const string ProcessName = "Card Shop Simulator";
        public const string NexusDomain = "tcgcardshopsimulator";

        public static bool IsValidPath(string path) =>
            !string.IsNullOrWhiteSpace(path) && File.Exists(Path.Combine(path, ExeName));

        public static bool IsRunning()
        {
            try { return Process.GetProcessesByName(ProcessName).Length > 0; }
            catch { return false; }
        }

        /// <summary>Sucht das Spiel in allen Steam-Bibliotheken. Liefert Pfad und Steam-App-ID (falls gefunden).</summary>
        public static (string Path, string AppId) Locate()
        {
            foreach (string lib in SteamLibraries())
            {
                string steamapps = Path.Combine(lib, "steamapps");
                string candidate = Path.Combine(steamapps, "common", FolderName);
                if (!IsValidPath(candidate)) continue;
                return (candidate, FindAppId(steamapps));
            }
            return (null, null);
        }

        public static string FindAppIdFor(string gamePath)
        {
            try
            {
                // <lib>\steamapps\common\<Spiel>  ->  <lib>\steamapps
                var steamapps = Directory.GetParent(gamePath)?.Parent;
                return steamapps == null ? null : FindAppId(steamapps.FullName);
            }
            catch
            {
                return null;
            }
        }

        private static string FindAppId(string steamapps)
        {
            try
            {
                foreach (string acf in Directory.GetFiles(steamapps, "appmanifest_*.acf"))
                {
                    string text = File.ReadAllText(acf);
                    var dir = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"");
                    if (!dir.Success || !string.Equals(dir.Groups[1].Value, FolderName, StringComparison.OrdinalIgnoreCase)) continue;
                    var id = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"");
                    if (id.Success) return id.Groups[1].Value;
                }
            }
            catch
            {
                // egal, dann ohne App-ID
            }
            return null;
        }

        private static IEnumerable<string> SteamLibraries()
        {
            var roots = new List<string>();
            if (OperatingSystem.IsWindows())
            {
                foreach (var (hive, key, value) in new[]
                {
                    (Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                    (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                    (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
                })
                {
                    try
                    {
                        using var k = hive.OpenSubKey(key);
                        if (k?.GetValue(value) is string p && Directory.Exists(p)) roots.Add(p.Replace('/', '\\'));
                    }
                    catch
                    {
                        // weiter
                    }
                }
                roots.Add(@"C:\Program Files (x86)\Steam");
            }
            else
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                roots.Add(Path.Combine(home, ".steam", "steam"));
                roots.Add(Path.Combine(home, ".local", "share", "Steam"));
            }

            var libs = new List<string>();
            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root)) continue;
                libs.Add(root);
                string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                try
                {
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
                }
                catch
                {
                    // weiter
                }
            }
            // Häufige Orte als letzte Rettung
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            {
                libs.Add(Path.Combine(drive.RootDirectory.FullName, "SteamLibrary"));
            }
            return libs.Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }
}
