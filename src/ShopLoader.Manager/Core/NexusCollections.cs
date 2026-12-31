using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    public sealed class CollectionInfo
    {
        public string Slug { get; init; }
        public string Game { get; init; }
        public string Name { get; init; }
        public string Summary { get; init; }
        public int Revision { get; init; }
        public List<CollectionEntry> Mods { get; init; } = new List<CollectionEntry>();
    }

    public sealed class CollectionEntry
    {
        public int ModId { get; init; }
        public int FileId { get; init; }
        public string ModName { get; init; }
        public string FileName { get; init; }
        public string FileTitle { get; init; }
        public string Version { get; init; }
        public bool Optional { get; init; }
    }

    /// <summary>Kollektionen gibt es nur ueber die GraphQL-API (v2) von Nexus.</summary>
    public static class NexusCollections
    {
        private const string Query = @"
query($slug: String, $domain: String, $revision: Int) {
  collectionRevision(slug: $slug, domainName: $domain, revision: $revision, viewAdultContent: true) {
    revisionNumber
    collection { name summary slug }
    modFiles {
      fileId
      optional
      version
      file { modId name version uri mod { name } }
    }
  }
}";

        private const string LatestQuery = @"
query($slug: String, $domain: String) {
  collection(slug: $slug, domainName: $domain, viewAdultContent: true) {
    name summary slug
    latestPublishedRevision {
      revisionNumber
      modFiles {
        fileId
        optional
        version
        file { modId name version uri mod { name } }
      }
    }
  }
}";

        private static readonly HttpClient Http = CreateHttp();

        private static HttpClient CreateHttp()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            NexusClient.AddAppHeaders(http.DefaultRequestHeaders);
            return http;
        }

        public static async Task<CollectionInfo> Get(NexusAuth auth, string game, string slug, int? revision, CancellationToken ct = default)
        {
            if (!NexusAccess.Enabled || !auth.SignedIn) throw new NexusException(HttpStatusCode.Unauthorized, "Nicht bei Nexus angemeldet (Einstellungen > Nexus Mods).");
            object variables = revision.HasValue
                ? new Dictionary<string, object> { ["slug"] = slug, ["domain"] = game, ["revision"] = revision.Value }
                : new Dictionary<string, object> { ["slug"] = slug, ["domain"] = game };
            string body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["query"] = revision.HasValue ? Query : LatestQuery,
                ["variables"] = variables,
            });

            HttpRequestMessage Create() => new HttpRequestMessage(HttpMethod.Post, "https://api.nexusmods.com/v2/graphql")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            using var resp = await auth.Send(Http, Create, ct).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new NexusException(resp.StatusCode, $"Nexus antwortet bei der Kollektion mit {(int)resp.StatusCode}.");

            return Parse(text, game, slug, revision.HasValue);
        }

        public static CollectionInfo Parse(string text, string game, string slug, bool byRevision)
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                string msg = errors[0].TryGetProperty("message", out var m) ? m.GetString() : "unbekannter Fehler";
                throw new NexusException(HttpStatusCode.BadRequest, "Kollektion nicht gefunden oder nicht abrufbar: " + msg);
            }

            var data = root.GetProperty("data");
            JsonElement rev, coll;
            if (byRevision)
            {
                rev = data.GetProperty("collectionRevision");
                coll = rev.GetProperty("collection");
            }
            else
            {
                coll = data.GetProperty("collection");
                rev = coll.GetProperty("latestPublishedRevision");
                if (rev.ValueKind != JsonValueKind.Object) throw new NexusException(HttpStatusCode.NotFound, "Die Kollektion hat noch keine veröffentlichte Version.");
            }

            var info = new CollectionInfo
            {
                Slug = Str(coll, "slug") ?? slug,
                Game = game,
                Name = Str(coll, "name"),
                Summary = Str(coll, "summary"),
                Revision = rev.TryGetProperty("revisionNumber", out var rn) && rn.ValueKind == JsonValueKind.Number ? rn.GetInt32() : 0,
            };
            foreach (var mf in rev.GetProperty("modFiles").EnumerateArray())
            {
                var file = mf.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.Object ? f : default;
                if (file.ValueKind != JsonValueKind.Object) continue; // Datei geloescht oder versteckt
                info.Mods.Add(new CollectionEntry
                {
                    FileId = mf.GetProperty("fileId").GetInt32(),
                    Optional = mf.TryGetProperty("optional", out var o) && o.ValueKind == JsonValueKind.True,
                    ModId = file.GetProperty("modId").GetInt32(),
                    FileTitle = Str(file, "name"),
                    FileName = Str(file, "uri"),
                    Version = Str(file, "version") ?? Str(mf, "version"),
                    ModName = file.TryGetProperty("mod", out var mod) && mod.ValueKind == JsonValueKind.Object ? Str(mod, "name") : null,
                });
            }
            return info;
        }

        private static string Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
