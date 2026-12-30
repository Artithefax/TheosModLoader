using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Installiert ShopLoader (aus payload\ neben dem Manager), Unity Doorstop und auf Wunsch BepInEx 5.
    /// Es gibt nur eine winhttp.dll (Doorstop): sie startet ShopLoader, ShopLoader startet danach BepInEx.
    /// </summary>
    public sealed class LoaderSetup
    {
        public const string FallbackBepInExUrl = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.4/BepInEx_win_x64_5.4.23.4.zip";

        private const string DoorstopConfig =
@"# TheosModLoader - Konfiguration für Unity Doorstop (vom Manager geschrieben)
[General]
enabled=true
target_assembly=ShopLoader\core\ShopLoader.Bootstrap.dll
redirect_output_log=false
boot_config_override=
ignore_disable_switch=false

[UnityMono]
dll_search_path_override=
debug_enabled=false
debug_address=127.0.0.1:10000
debug_suspend=false
";

        private readonly string _game;
        public LoaderSetup(string gamePath) { _game = gamePath; }

        public static string PayloadCoreDir => Path.Combine(AppContext.BaseDirectory, "payload", "ShopLoader", "core");
        private string CoreDir => Path.Combine(_game, "ShopLoader", "core");
        private string BepInExDisabledFlag => Path.Combine(_game, "ShopLoader", "bepinex.disabled");
        private static string CacheDir => Path.Combine(Settings.Dir, "cache");

        public static Version PayloadVersion => ReadVersion(Path.Combine(PayloadCoreDir, "ShopLoader.Core.dll"));
        public Version InstalledVersion => ReadVersion(Path.Combine(CoreDir, "ShopLoader.Core.dll"));
        public Version BepInExVersion => ReadVersion(Path.Combine(_game, "BepInEx", "core", "BepInEx.dll"));
        public bool BepInExInstalled => File.Exists(Path.Combine(_game, "BepInEx", "core", "BepInEx.Preloader.dll"));
        public bool BepInExEnabled => BepInExInstalled && !File.Exists(BepInExDisabledFlag);
        public bool HasDoorstop => File.Exists(Path.Combine(_game, "winhttp.dll"));

        /// <summary>doorstop_config.ini zeigt auf etwas anderes als ShopLoader (z. B. auf BepInEx selbst).</summary>
        public bool DoorstopPointsElsewhere
        {
            get
            {
                string ini = Path.Combine(_game, "doorstop_config.ini");
                if (!File.Exists(ini)) return false;
                var line = File.ReadAllLines(ini).FirstOrDefault(l => l.TrimStart().StartsWith("target_assembly", StringComparison.OrdinalIgnoreCase));
                return line != null && line.IndexOf("ShopLoader.Bootstrap.dll", StringComparison.OrdinalIgnoreCase) < 0;
            }
        }

        /// <summary>ShopLoader fehlt, ist falsch eingetragen oder älter als die Version, die der Manager mitbringt.</summary>
        public bool LoaderNeedsUpdate => PayloadVersion != null && (!LoaderReady || InstalledVersion < PayloadVersion);
        public bool LoaderReady => InstalledVersion != null && HasDoorstop && !DoorstopPointsElsewhere;

        private static Version ReadVersion(string dll)
        {
            try { return File.Exists(dll) ? AssemblyName.GetAssemblyName(dll).Version : null; }
            catch { return null; }
        }

        public async Task InstallShopLoader(IProgress<string> log, CancellationToken ct = default)
        {
            EnsureGameClosed();
            if (!Directory.Exists(PayloadCoreDir) || !File.Exists(Path.Combine(PayloadCoreDir, "ShopLoader.Bootstrap.dll")))
                throw new InvalidOperationException("TheosModLoader-Dateien fehlen neben dem Manager (Ordner payload). Manager bitte neu entpacken.");

            if (!HasDoorstop)
            {
                log.Report("Lade Unity Doorstop (aus dem BepInEx-Paket) ...");
                string zip = await GetBepInExZip(log, ct);
                ExtractEntry(zip, "winhttp.dll", Path.Combine(_game, "winhttp.dll"));
            }
            File.WriteAllText(Path.Combine(_game, "doorstop_config.ini"), DoorstopConfig);

            // core\ komplett ersetzen, damit alte Dateien (z. B. 0Harmony.dll von 0.2/0.3) nicht liegen bleiben
            if (Directory.Exists(CoreDir)) Directory.Delete(CoreDir, true);
            CopyDir(PayloadCoreDir, CoreDir);
            Directory.CreateDirectory(Path.Combine(_game, "Mods"));
            log.Report($"TheosModLoader {PayloadVersion?.ToString(3)} installiert.");
        }

        public void UninstallShopLoader(IProgress<string> log)
        {
            EnsureGameClosed();
            foreach (string f in new[] { "winhttp.dll", "doorstop_config.ini" })
            {
                string p = Path.Combine(_game, f);
                if (File.Exists(p)) File.Delete(p);
            }
            if (Directory.Exists(CoreDir)) Directory.Delete(CoreDir, true);
            log.Report("TheosModLoader entfernt. Mods, Einstellungen und Karten-IDs bleiben erhalten. Das Spiel startet jetzt ohne Mods.");
        }

        public async Task InstallBepInEx(IProgress<string> log, CancellationToken ct = default)
        {
            EnsureGameClosed();
            string zip = await GetBepInExZip(log, ct);
            string tmp = Path.Combine(Path.GetTempPath(), "ShopLoaderManager", "bepinex-" + Guid.NewGuid().ToString("N"));
            try
            {
                ArchiveTools.Extract(zip, tmp);
                string src = Path.Combine(tmp, "BepInEx");
                if (!Directory.Exists(src)) throw new InvalidOperationException("Im BepInEx-Paket fehlt der Ordner BepInEx.");
                // Nur BepInEx\ übernehmen. winhttp.dll und doorstop_config.ini von BepInEx bleiben weg,
                // gestartet wird BepInEx von ShopLoader aus.
                CopyDir(src, Path.Combine(_game, "BepInEx"));
                Directory.CreateDirectory(Path.Combine(_game, "BepInEx", "plugins"));
                if (File.Exists(BepInExDisabledFlag)) File.Delete(BepInExDisabledFlag);
                log.Report($"BepInEx {BepInExVersion?.ToString()} installiert.");
                if (!HasDoorstop) ExtractEntry(zip, "winhttp.dll", Path.Combine(_game, "winhttp.dll"));
            }
            finally
            {
                TryDelete(tmp);
            }
            if (!LoaderReady) await InstallShopLoader(log, ct);
        }

        public void SetBepInExEnabled(bool enabled)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BepInExDisabledFlag));
            if (enabled && File.Exists(BepInExDisabledFlag)) File.Delete(BepInExDisabledFlag);
            if (!enabled) File.WriteAllText(BepInExDisabledFlag, "BepInEx wird von TheosModLoader nicht gestartet, solange diese Datei existiert.");
        }

        public void EnsureGameClosed()
        {
            if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
        }

        /// <summary>Neuestes BepInEx 5 (win x64) von GitHub, zwischengespeichert. Fällt auf eine bekannte Version zurück.</summary>
        private static async Task<string> GetBepInExZip(IProgress<string> log, CancellationToken ct)
        {
            Directory.CreateDirectory(CacheDir);
            string url = FallbackBepInExUrl;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TheosModLoader", SelfUpdater.Current.ToString(3)));
                string json = await http.GetStringAsync("https://api.github.com/repos/BepInEx/BepInEx/releases?per_page=30", ct);
                using var doc = JsonDocument.Parse(json);
                foreach (var rel in doc.RootElement.EnumerateArray())
                {
                    if (rel.GetProperty("prerelease").GetBoolean()) continue;
                    if (!(rel.GetProperty("tag_name").GetString() ?? "").StartsWith("v5.")) continue;
                    var asset = rel.GetProperty("assets").EnumerateArray()
                        .FirstOrDefault(a => (a.GetProperty("name").GetString() ?? "").StartsWith("BepInEx_win_x64_5.") &&
                                             a.GetProperty("name").GetString().EndsWith(".zip"));
                    if (asset.ValueKind == JsonValueKind.Object)
                    {
                        url = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                log.Report($"GitHub nicht erreichbar ({ex.Message}), nehme BepInEx 5.4.23.4.");
            }

            string file = Path.Combine(CacheDir, Path.GetFileName(new Uri(url).LocalPath));
            if (!File.Exists(file))
            {
                log.Report("Lade " + Path.GetFileName(file) + " ...");
                await NexusClient.Download(url, file, null, ct);
            }
            return file;
        }

        private static void ExtractEntry(string zip, string entryName, string target)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "ShopLoaderManager", "x-" + Guid.NewGuid().ToString("N"));
            try
            {
                ArchiveTools.Extract(zip, tmp);
                string found = Directory.GetFiles(tmp, entryName, SearchOption.AllDirectories).FirstOrDefault();
                if (found == null) throw new InvalidOperationException(entryName + " nicht im Paket gefunden.");
                File.Copy(found, target, true);
            }
            finally
            {
                TryDelete(tmp);
            }
        }

        public static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));
            foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(dst, Path.GetRelativePath(src, file)), true);
        }

        public static void TryDelete(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch { /* Temp-Reste sind egal */ }
        }
    }
}
