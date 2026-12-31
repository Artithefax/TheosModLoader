using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    public sealed class NexusMod
    {
        [JsonPropertyName("mod_id")] public int ModId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("summary")] public string Summary { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("author")] public string Author { get; set; }
        [JsonPropertyName("picture_url")] public string PictureUrl { get; set; }
        [JsonPropertyName("available")] public bool Available { get; set; } = true;
    }

    public sealed class NexusFile
    {
        [JsonPropertyName("file_id")] public int FileId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("category_name")] public string Category { get; set; }
        [JsonPropertyName("is_primary")] public bool IsPrimary { get; set; }
        [JsonPropertyName("file_name")] public string FileName { get; set; }
        [JsonPropertyName("size_kb")] public long SizeKb { get; set; }
        [JsonPropertyName("uploaded_timestamp")] public long Uploaded { get; set; }
    }

    internal sealed class NexusFileList
    {
        [JsonPropertyName("files")] public List<NexusFile> Files { get; set; } = new List<NexusFile>();
    }

    internal sealed class NexusDownloadLink
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("short_name")] public string ShortName { get; set; }
        [JsonPropertyName("URI")] public string Uri { get; set; }
    }

    public sealed class NexusException : Exception
    {
        public HttpStatusCode Status { get; }
        public NexusException(HttpStatusCode status, string message) : base(message) { Status = status; }
    }

    /// <summary>
    /// Zugriff auf die Nexus-Mods-API (v1). Regeln von Nexus: Header Application-Name/-Version,
    /// Aufrufe nur auf Nutzeraktion, die Anmeldung bleibt auf dem Rechner.
    /// </summary>
    public sealed class NexusClient
    {
        public const string AppName = "TheosModLoader";
        private static readonly HttpClient Http = CreateHttp();
        private readonly NexusAuth _auth;

        public NexusClient(NexusAuth auth) { _auth = auth; }

        public bool SignedIn => NexusAccess.Enabled && _auth?.SignedIn == true;

        private static HttpClient CreateHttp()
        {
            var http = new HttpClient { BaseAddress = new Uri("https://api.nexusmods.com/"), Timeout = TimeSpan.FromSeconds(30) };
            AddAppHeaders(http.DefaultRequestHeaders);
            return http;
        }

        /// <summary>Kennzeichnung des Programms, die Nexus bei jeder Anfrage verlangt.</summary>
        public static void AddAppHeaders(HttpRequestHeaders headers)
        {
            string version = typeof(NexusClient).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
            headers.Add("Application-Name", AppName);
            headers.Add("Application-Version", version);
            headers.UserAgent.Add(new ProductInfoHeaderValue(AppName, version));
            headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        private async Task<T> Get<T>(string path, CancellationToken ct)
        {
            if (!SignedIn) throw new NexusException(HttpStatusCode.Unauthorized, "Nicht bei Nexus angemeldet (Einstellungen > Nexus Mods).");
            using var resp = await _auth.Send(Http, () => new HttpRequestMessage(HttpMethod.Get, path), ct).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string msg = TryMessage(body) ?? resp.ReasonPhrase;
                throw new NexusException(resp.StatusCode, resp.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Nexus lehnt die Anmeldung ab. Bitte in den Einstellungen neu anmelden.",
                    HttpStatusCode.TooManyRequests => "Nexus-Anfragegrenze erreicht. Bitte später erneut versuchen.",
                    HttpStatusCode.NotFound => "Bei Nexus nicht gefunden (Mod gelöscht oder versteckt?).",
                    _ => $"Nexus antwortet mit {(int)resp.StatusCode}: {msg}",
                });
            }
            return JsonSerializer.Deserialize<T>(body);
        }

        private static string TryMessage(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("message", out var m)) return m.GetString();
            }
            catch
            {
            }
            return null;
        }

        public Task<NexusMod> GetMod(string game, int modId, CancellationToken ct = default) =>
            Get<NexusMod>($"v1/games/{game}/mods/{modId}.json", ct);

        public async Task<List<NexusFile>> GetFiles(string game, int modId, CancellationToken ct = default) =>
            (await Get<NexusFileList>($"v1/games/{game}/mods/{modId}/files.json", ct).ConfigureAwait(false)).Files;

        /// <summary>Hauptdatei: die als primär markierte, sonst die neueste MAIN-Datei, sonst die neueste überhaupt.</summary>
        public static NexusFile PickMainFile(IEnumerable<NexusFile> files)
        {
            var list = files.Where(f => !string.Equals(f.Category, "OLD_VERSION", StringComparison.OrdinalIgnoreCase)
                                        && !string.Equals(f.Category, "ARCHIVED", StringComparison.OrdinalIgnoreCase)).ToList();
            return list.Where(f => string.Equals(f.Category, "MAIN", StringComparison.OrdinalIgnoreCase))
                       .OrderByDescending(f => f.IsPrimary).ThenByDescending(f => f.Uploaded).FirstOrDefault()
                   ?? list.OrderByDescending(f => f.Uploaded).FirstOrDefault();
        }

        /// <summary>
        /// Download-Adresse einer Datei. Premium-Konten bekommen sie direkt. Kostenlose Konten brauchen
        /// key/expires aus einem nxm-Link (Knopf "Mod Manager Download" auf der Website), sonst 403.
        /// </summary>
        public async Task<string> GetDownloadUrl(string game, int modId, int fileId, string key = null, string expires = null, CancellationToken ct = default)
        {
            string path = $"v1/games/{game}/mods/{modId}/files/{fileId}/download_link.json";
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(expires))
                path += $"?key={Uri.EscapeDataString(key)}&expires={Uri.EscapeDataString(expires)}";
            var links = await Get<List<NexusDownloadLink>>(path, ct).ConfigureAwait(false);
            var best = links?.FirstOrDefault(l => !string.IsNullOrEmpty(l.Uri));
            if (best == null) throw new NexusException(HttpStatusCode.NotFound, "Nexus hat keinen Download-Link geliefert.");
            return best.Uri;
        }

        /// <summary>Datei herunterladen (Download-Server, ohne Anmeldedaten).</summary>
        public static async Task Download(string url, string target, IProgress<double> progress, CancellationToken ct = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            string tmp = target + ".part";
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = File.Create(tmp))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    if (total > 0) progress?.Report((double)done / total.Value);
                }
            }
            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
            progress?.Report(1);
        }
    }
}
