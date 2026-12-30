using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    /// <summary>Ein Eintrag im Mod-Katalog (catalog/catalog.json im Repo). Nur ein Verweis, nie die Mod selbst.</summary>
    public sealed class CatalogEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("author")] public string Author { get; set; }
        [JsonPropertyName("summary")] public string Summary { get; set; }
        /// <summary>"Besitzer/Repo", installiert wird aus dem neuesten Release.</summary>
        [JsonPropertyName("github")] public string GitHub { get; set; }
        /// <summary>Mod-Nummer auf Nexus, geöffnet wird nur die Seite.</summary>
        [JsonPropertyName("nexus")] public int? Nexus { get; set; }
        /// <summary>Welche Datei des Releases (mit * als Platzhalter). Ohne Angabe muss sie eindeutig sein.</summary>
        [JsonPropertyName("asset")] public string Asset { get; set; }
        [JsonPropertyName("requires")] public List<string> Requires { get; set; }

        [JsonIgnore] public bool IsGitHub => GitHub != null;
        /// <summary>Adressen werden hier gebaut und nie aus dem Katalog übernommen.</summary>
        [JsonIgnore] public string PageUrl => IsGitHub ? "https://github.com/" + GitHub : $"https://www.nexusmods.com/{Game.NexusDomain}/mods/{Nexus}";
    }

    public sealed class Catalog
    {
        public const int SupportedSchema = 1;
        public const string Url = "https://raw.githubusercontent.com/" + SelfUpdater.DefaultRepo + "/main/catalog/catalog.json";
        public const string HelpUrl = "https://github.com/" + SelfUpdater.DefaultRepo + "/blob/main/catalog/README.md";
        private const int MaxBytes = 2 * 1024 * 1024;

        public List<CatalogEntry> Mods { get; private init; } = new List<CatalogEntry>();
        public List<string> Problems { get; } = new List<string>();
        public string Updated { get; private init; }
        /// <summary>Warum statt der Liste von GitHub eine gespeicherte gezeigt wird (null = frisch geladen).</summary>
        public string OfflineReason { get; private set; }

        private sealed class FileModel
        {
            [JsonPropertyName("schema")] public int Schema { get; set; }
            [JsonPropertyName("updated")] public string Updated { get; set; }
            [JsonPropertyName("mods")] public List<JsonElement> Mods { get; set; }
        }

        private static string CachePath => Path.Combine(Settings.Dir, "catalog.json");

        /// <summary>Lädt den Katalog von GitHub; ohne Verbindung den zuletzt geladenen, sonst den mitgelieferten.</summary>
        public static async Task<Catalog> Load(CancellationToken ct)
        {
            string reason;
            try
            {
                using var http = GitHubReleases.NewClient(TimeSpan.FromSeconds(20));
                http.MaxResponseContentBufferSize = MaxBytes;
                string json = await http.GetStringAsync(Url, ct);
                var fresh = Parse(json);
                try { Directory.CreateDirectory(Settings.Dir); File.WriteAllText(CachePath, json); } catch { /* dann ohne Zwischenspeicher */ }
                return fresh;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is JsonException || ex is InvalidOperationException ||
                                       (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                reason = ex is OperationCanceledException ? "Zeitüberschreitung" : ex.Message;
            }
            Catalog c = null;
            try { if (File.Exists(CachePath)) c = Parse(File.ReadAllText(CachePath)); } catch { /* kaputt: mitgelieferte Liste */ }
            c ??= Parse(BuiltIn());
            c.OfflineReason = reason;
            return c;
        }

        public static string BuiltIn()
        {
            using var s = typeof(Catalog).Assembly.GetManifestResourceStream("catalog.json");
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }

        /// <summary>Liest den Katalog. Fehlerhafte Einträge landen in Problems, der Rest bleibt nutzbar.</summary>
        public static Catalog Parse(string json)
        {
            var file = JsonSerializer.Deserialize<FileModel>(json);
            if (file?.Mods == null || file.Schema < 1) throw new InvalidOperationException("Der Katalog hat ein unbekanntes Format.");
            if (file.Schema > SupportedSchema) throw new InvalidOperationException("Der Katalog braucht eine neuere Version von TheosModLoader.");
            var c = new Catalog { Updated = file.Updated };
            var ids = new HashSet<string>();
            for (int i = 0; i < file.Mods.Count; i++)
            {
                CatalogEntry e;
                try { e = file.Mods[i].Deserialize<CatalogEntry>(); }
                catch (JsonException) { c.Problems.Add($"Eintrag {i + 1}: falscher Datentyp"); continue; }
                string problem = Check(e);
                if (problem == null && !ids.Add(e.Id)) problem = "id kommt doppelt vor";
                if (problem != null) { c.Problems.Add($"Eintrag {i + 1} ({e?.Id ?? "ohne id"}): {problem}"); continue; }
                c.Mods.Add(e);
            }
            foreach (var e in c.Mods)
                foreach (string r in e.Requires ?? new List<string>())
                    if (!ids.Contains(r)) c.Problems.Add($"{e.Id}: requires nennt \"{r}\", das nicht im Katalog steht");
            return c;
        }

        private static string Check(CatalogEntry e)
        {
            if (e == null) return "leer";
            if (e.Id == null || !Regex.IsMatch(e.Id, @"\A[a-z0-9_.-]+\z")) return "id fehlt oder ist ungültig";
            if (string.IsNullOrWhiteSpace(e.Name)) return "name fehlt";
            if ((e.GitHub == null) == (e.Nexus == null)) return "genau eines von github und nexus angeben";
            if (e.GitHub != null && !GitHubReleases.IsRepo(e.GitHub)) return "github muss Besitzer/Repo sein";
            if (e.Nexus <= 0) return "nexus ist keine gültige Nummer";
            return null;
        }

        /// <summary>Die installierte Mod zu einem Eintrag, oder null.</summary>
        public static InstalledMod FindInstalled(CatalogEntry e, IEnumerable<InstalledMod> mods) =>
            mods.FirstOrDefault(m => e.IsGitHub
                ? string.Equals(m.Meta?.GitHubRepo, e.GitHub, StringComparison.OrdinalIgnoreCase)
                : m.Meta?.NexusModId == e.Nexus && (m.Meta.NexusGame ?? Game.NexusDomain) == Game.NexusDomain);
    }
}
