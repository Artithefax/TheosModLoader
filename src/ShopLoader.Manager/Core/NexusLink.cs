using System;
using System.Text.RegularExpressions;
using System.Web;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Ein Verweis auf eine Mod bei Nexus Mods. Erkannt werden:
    ///  - https://www.nexusmods.com/&lt;spiel&gt;/mods/&lt;id&gt; (auch mit ?tab=files&amp;file_id=&lt;datei&gt;)
    ///  - https://www.nexusmods.com/games/&lt;spiel&gt;/mods/&lt;id&gt;
    ///  - nxm://&lt;spiel&gt;/mods/&lt;id&gt;/files/&lt;datei&gt;?key=...&amp;expires=...&amp;user_id=...
    /// </summary>
    public sealed class NexusLink
    {
        public string Game { get; private set; }
        public int ModId { get; private set; }
        public int? FileId { get; private set; }
        public string Key { get; private set; }
        public string Expires { get; private set; }
        public bool IsNxm { get; private set; }

        /// <summary>Gesetzt, wenn der Link auf eine Kollektion zeigt (statt auf eine Mod).</summary>
        public string CollectionSlug { get; private set; }
        public int? CollectionRevision { get; private set; }
        public bool IsCollection => CollectionSlug != null;
        public string CollectionUrl => $"https://www.nexusmods.com/games/{Game}/collections/{CollectionSlug}";
        public string Raw { get; private set; }

        public string PageUrl => $"https://www.nexusmods.com/{Game}/mods/{ModId}";
        public string FilesUrl => PageUrl + "?tab=files" + (FileId.HasValue ? "&file_id=" + FileId.Value : "");

        private static readonly Regex Web = new Regex(
            @"^https?://(?:www\.|next\.)?nexusmods\.com/(?:games/)?(?<game>[a-z0-9]+)/mods/(?<mod>\d+)(?<rest>[^\s]*)$",
            RegexOptions.IgnoreCase);

        private static readonly Regex Nxm = new Regex(
            @"^nxm://(?<game>[a-z0-9]+)/mods/(?<mod>\d+)/files/(?<file>\d+)(?<query>\?[^\s]*)?$",
            RegexOptions.IgnoreCase);

        private static readonly Regex Collection = new Regex(
            @"^(?:https?://(?:www\.|next\.)?nexusmods\.com/(?:games/)?|nxm://)(?<game>[a-z0-9]+)/collections/(?<slug>[a-z0-9]+)(?:/revisions/(?<rev>\d+))?(?:[/?#][^\s]*)?$",
            RegexOptions.IgnoreCase);

        public static bool TryParse(string text, out NexusLink link)
        {
            link = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim().Trim('"', '\'', '<', '>');
            if (text.Length > 2000 || text.Contains('\n')) return false;

            var c = Collection.Match(text);
            if (c.Success)
            {
                link = new NexusLink
                {
                    Game = c.Groups["game"].Value.ToLowerInvariant(),
                    CollectionSlug = c.Groups["slug"].Value.ToLowerInvariant(),
                    CollectionRevision = c.Groups["rev"].Success ? int.Parse(c.Groups["rev"].Value) : (int?)null,
                    IsNxm = text.StartsWith("nxm:", StringComparison.OrdinalIgnoreCase),
                    Raw = text,
                };
                return true;
            }

            var m = Nxm.Match(text);
            if (m.Success)
            {
                var q = HttpUtility.ParseQueryString(m.Groups["query"].Success ? m.Groups["query"].Value : "");
                link = new NexusLink
                {
                    Game = m.Groups["game"].Value.ToLowerInvariant(),
                    ModId = int.Parse(m.Groups["mod"].Value),
                    FileId = int.Parse(m.Groups["file"].Value),
                    Key = q["key"],
                    Expires = q["expires"],
                    IsNxm = true,
                    Raw = text,
                };
                return true;
            }

            m = Web.Match(text);
            if (m.Success)
            {
                int? fileId = null;
                string rest = m.Groups["rest"].Value;
                int qi = rest.IndexOf('?');
                if (qi >= 0)
                {
                    var q = HttpUtility.ParseQueryString(rest.Substring(qi));
                    if (int.TryParse(q["file_id"], out int f)) fileId = f;
                }
                link = new NexusLink
                {
                    Game = m.Groups["game"].Value.ToLowerInvariant(),
                    ModId = int.Parse(m.Groups["mod"].Value),
                    FileId = fileId,
                    Raw = text,
                };
                return true;
            }
            return false;
        }

        public static NexusLink ForMod(string game, int modId) => new NexusLink { Game = game, ModId = modId, Raw = $"https://www.nexusmods.com/{game}/mods/{modId}" };

        public override string ToString() => IsCollection ? CollectionUrl : IsNxm ? $"nxm {Game}/{ModId}/{FileId}" : PageUrl;
    }
}
