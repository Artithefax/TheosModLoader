using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    /// <summary>Mods aus GitHub-Releases. Ohne Anmeldung erlaubt GitHub 60 Abfragen pro Stunde, deshalb nur auf Klick.</summary>
    public static class GitHubReleases
    {
        public sealed class Asset
        {
            public string Name { get; init; }
            public string Url { get; init; }
            public string Sha256 { get; init; }
            public long Size { get; init; }
        }

        public sealed class Release
        {
            public string Repo { get; init; }
            public string Tag { get; init; }
            public List<Asset> Assets { get; init; }
            public string Page => $"https://github.com/{Repo}/releases";
        }

        public static bool IsRepo(string s) =>
            s != null && Regex.IsMatch(s, @"\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9._-]+\z") && !s.EndsWith("/.") && !s.EndsWith("/..");

        internal static HttpClient NewClient(TimeSpan timeout)
        {
            var http = new HttpClient { Timeout = timeout };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TheosModLoader/" + SelfUpdater.Current.ToString(3));
            return http;
        }

        /// <summary>Neuester Release (ohne Vorabversionen), oder null, wenn es keinen gibt.</summary>
        public static async Task<Release> GetLatest(string repo, CancellationToken ct)
        {
            if (!IsRepo(repo)) throw new InvalidOperationException("Ungültiges GitHub-Repo: " + repo);
            using var http = NewClient(TimeSpan.FromSeconds(30));
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            if (resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == HttpStatusCode.TooManyRequests)
                throw new InvalidOperationException("GitHub lässt gerade keine Abfrage zu (Limit erreicht), später erneut versuchen.");
            resp.EnsureSuccessStatusCode();
            return Parse(repo, await resp.Content.ReadAsStringAsync(ct));
        }

        public static Release Parse(string repo, string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var assets = new List<Asset>();
            if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var a in list.EnumerateArray())
                {
                    string name = Str(a, "name"), url = Str(a, "browser_download_url"), digest = Str(a, "digest");
                    if (name == null || url == null || !url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) continue;
                    assets.Add(new Asset
                    {
                        Name = name,
                        Url = url,
                        Sha256 = digest != null && digest.StartsWith("sha256:") ? digest.Substring(7).ToLowerInvariant() : null,
                        Size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0,
                    });
                }
            return new Release { Repo = repo, Tag = Str(root, "tag_name"), Assets = assets };
        }

        /// <summary>Die Mod-Datei des Releases, oder null, wenn sie nicht eindeutig ist.</summary>
        public static Asset Pick(Release r, string pattern)
        {
            bool Archive(Asset a) => ArchiveTools.IsArchive(a.Name);
            bool Dll(Asset a) => a.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var usable = r.Assets.Where(a => Archive(a) || Dll(a)).ToList();
            if (!string.IsNullOrWhiteSpace(pattern))
            {
                var rx = new Regex(@"\A" + Regex.Escape(pattern).Replace("\\*", ".*") + @"\z", RegexOptions.IgnoreCase);
                usable = usable.Where(a => rx.IsMatch(a.Name)).ToList();
                return usable.Count == 1 ? usable[0] : null;
            }
            var archives = usable.Where(Archive).ToList();
            if (archives.Count > 0) return archives.Count == 1 ? archives[0] : null;
            return usable.Count == 1 ? usable[0] : null;
        }

        /// <summary>Lädt die Datei in einen eigenen Temp-Ordner und prüft die SHA-256-Summe, wenn GitHub eine nennt.</summary>
        public static async Task<string> Download(Asset a, IProgress<double> progress, CancellationToken ct)
        {
            string dir = Path.Combine(Path.GetTempPath(), "ShopLoaderManager", "github-" + Guid.NewGuid().ToString("N"));
            try
            {
                string target = Path.Combine(dir, ModInstaller.SafeName(Path.GetFileNameWithoutExtension(a.Name)) + Path.GetExtension(a.Name));
                await NexusClient.Download(a.Url, target, progress, ct);
                if (a.Sha256 != null)
                {
                    using var fs = File.OpenRead(target);
                    string hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                    if (hash != a.Sha256) throw new InvalidOperationException("Prüfsumme stimmt nicht. Die Datei wurde nicht installiert.");
                }
                return target;
            }
            catch
            {
                LoaderSetup.TryDelete(dir);
                throw;
            }
        }
    }
}
