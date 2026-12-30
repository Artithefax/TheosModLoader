using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Selbst-Update über GitHub Releases: releases/latest, Datei TheosModLoader-win-x64.zip, Prüfsumme aus dem Feld "digest".
    /// Die EXE wird an ihrem Platz ersetzt (der Pfad bleibt gleich, damit die nxm-Verknüpfung weiter stimmt), payload\ gleich mit.
    /// Die alte Version bleibt als .old liegen, bis die neue erfolgreich gestartet ist.
    /// </summary>
    public sealed class SelfUpdater
    {
        public const string DefaultRepo = "Artithefax/TheosModLoader";
        /// <summary>Vorläufiger Name aus Manager 0.4.x, steht dort noch in settings.json.</summary>
        public const string OldDefaultRepo = "Artithefax/ShopLoader";
        public const string AssetName = "TheosModLoader-win-x64.zip";
        private readonly string _repo;

        public SelfUpdater(string repo) { _repo = string.IsNullOrWhiteSpace(repo) ? DefaultRepo : repo.Trim(); }

        public static Version Current => typeof(SelfUpdater).Assembly.GetName().Version is Version v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);
        public static string ExePath => Environment.ProcessPath;
        public static string AppDir => AppContext.BaseDirectory;

        public sealed class Release
        {
            public Version Version { get; init; }
            public string Tag { get; init; }
            public string Url { get; init; }
            public string Sha256 { get; init; }
            public long Size { get; init; }
            public string Notes { get; init; }
            public string Page { get; init; }
        }

        private static HttpClient NewClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TheosModLoader/" + Current.ToString(3));
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return http;
        }

        /// <summary>Neueste Veröffentlichung, oder null, wenn es (noch) keine gibt.</summary>
        public async Task<Release> GetLatest(CancellationToken ct)
        {
            using var http = NewClient();
            using var resp = await http.GetAsync($"https://api.github.com/repos/{_repo}/releases/latest", ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 429) throw new InvalidOperationException("GitHub lässt gerade keine Abfrage zu (Limit erreicht), später erneut versuchen.");
            resp.EnsureSuccessStatusCode();
            return Parse(await resp.Content.ReadAsStringAsync(ct));
        }

        public static Release Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (tag == null || !Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
            if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
            if (!root.TryGetProperty("assets", out var assets)) return null;
            foreach (var a in assets.EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != AssetName) continue;
                string digest = a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null;
                return new Release
                {
                    Version = new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build)),
                    Tag = tag,
                    Url = a.GetProperty("browser_download_url").GetString(),
                    Sha256 = digest != null && digest.StartsWith("sha256:") ? digest.Substring(7).ToLowerInvariant() : null,
                    Size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0,
                    Notes = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null,
                    Page = root.TryGetProperty("html_url", out var h) ? h.GetString() : null,
                };
            }
            return null;
        }

        /// <summary>Lädt, prüft und tauscht die Dateien. Danach muss der Manager neu gestartet werden (RestartIntoNew).</summary>
        public async Task Apply(Release r, IProgress<string> log, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(r.Sha256)) throw new InvalidOperationException("Die Veröffentlichung hat keine Prüfsumme. Update aus Sicherheitsgründen abgebrochen.");
            if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Selbst-Update gibt es nur unter Windows.");
            string tmp = Path.Combine(Path.GetTempPath(), "ShopLoaderManager", "update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string zip = Path.Combine(tmp, AssetName);
                log.Report($"Lade Manager {r.Version.ToString(3)} ...");
                using (var http = NewClient())
                using (var resp = await http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var fs = File.Create(zip);
                    await resp.Content.CopyToAsync(fs, ct);
                }
                string hash;
                using (var fs = File.OpenRead(zip)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                if (hash != r.Sha256) throw new InvalidOperationException("Prüfsumme stimmt nicht. Die Datei wurde nicht übernommen.");

                string ex = Path.Combine(tmp, "x");
                ZipFile.ExtractToDirectory(zip, ex);
                string newExe = Path.Combine(ex, "TheosModLoader.exe");
                if (!File.Exists(newExe)) throw new InvalidOperationException("Im Update fehlt TheosModLoader.exe.");

                string exe = ExePath, dir = Path.GetDirectoryName(exe);
                string oldExe = exe + ".old";
                if (File.Exists(oldExe)) File.Delete(oldExe);
                File.Move(exe, oldExe);   // eine laufende EXE darf umbenannt werden
                try
                {
                    File.Copy(newExe, exe);
                    string newPayload = Path.Combine(ex, "payload"), payload = Path.Combine(dir, "payload"), oldPayload = payload + ".old";
                    if (Directory.Exists(newPayload))
                    {
                        LoaderSetup.TryDelete(oldPayload);
                        if (Directory.Exists(payload)) Directory.Move(payload, oldPayload);
                        LoaderSetup.CopyDir(newPayload, payload);
                    }
                    foreach (string f in Directory.GetFiles(ex).Where(f => !f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                        File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
                }
                catch
                {
                    // zurück auf den alten Stand
                    try { if (File.Exists(exe)) File.Delete(exe); File.Move(oldExe, exe); } catch { }
                    string payload = Path.Combine(dir, "payload"), oldPayload = payload + ".old";
                    try { if (Directory.Exists(oldPayload)) { LoaderSetup.TryDelete(payload); Directory.Move(oldPayload, payload); } } catch { }
                    throw;
                }
                log.Report($"Manager {r.Version.ToString(3)} ist bereit, starte neu ...");
            }
            finally
            {
                LoaderSetup.TryDelete(tmp);
            }
        }

        public static void RestartIntoNew()
        {
            Process.Start(new ProcessStartInfo(ExePath, $"--after-update {Environment.ProcessId}") { UseShellExecute = false, WorkingDirectory = AppDir });
        }

        /// <summary>Wird von der neuen Version beim Start aufgerufen: wartet auf die alte und räumt sie weg.</summary>
        public static void FinishUpdate(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--after-update" && int.TryParse(args[1], out int pid))
            {
                try { using var p = Process.GetProcessById(pid); p.WaitForExit(20000); } catch { }
            }
            Cleanup();
        }

        public static void Cleanup()
        {
            try
            {
                string exe = ExePath;
                if (exe != null && File.Exists(exe + ".old")) File.Delete(exe + ".old");
                LoaderSetup.TryDelete(Path.Combine(AppDir, "payload.old"));
            }
            catch
            {
                // alte EXE noch gesperrt: beim nächsten Start
            }
        }
    }
}
