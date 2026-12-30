using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Pruefung ohne Oberflaeche (fuer den Build): TheosModLoader --selftest &lt;spielordner&gt; &lt;archiv&gt;...</summary>
    internal static class SelfTest
    {
        public static int Run(string[] args)
        {
            try
            {
                var s = new Settings { GamePath = "x", NexusApiKey = "abc" };
                var back = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s));
                Console.WriteLine($"json ok: {back.GamePath} key={back.NexusApiKey}");
                Console.WriteLine("link ok: " + NexusLink.TryParse("nxm://tcgcardshopsimulator/mods/1/files/2?key=k&expires=3", out var l) + " " + l?.Key);
                var files = JsonSerializer.Deserialize<NexusFileListProbe>("{\"files\":[{\"file_id\":5,\"category_name\":\"MAIN\",\"uploaded_timestamp\":9}]}");
                Console.WriteLine("files ok: " + files.files.Length);
                foreach (string u in new[] { "https://www.nexusmods.com/games/tcgcardshopsimulator/collections/abc123", "https://www.nexusmods.com/games/tcgcardshopsimulator/collections/abc123/revisions/4", "nxm://tcgcardshopsimulator/collections/abc123/revisions/2", "https://next.nexusmods.com/tcgcardshopsimulator/collections/abc123?tab=mods" })
                    Console.WriteLine($"coll: {NexusLink.TryParse(u, out var cl)} {cl?.Game} {cl?.CollectionSlug} {cl?.CollectionRevision} nxm={cl?.IsNxm}");
                string gql = "{\"data\":{\"collection\":{\"name\":\"Test\",\"summary\":\"S\",\"slug\":\"abc123\",\"latestPublishedRevision\":{\"revisionNumber\":3,\"modFiles\":[" +
                             "{\"fileId\":11,\"optional\":false,\"version\":\"1.0\",\"file\":{\"modId\":5,\"name\":\"Main\",\"version\":\"1.0\",\"uri\":\"a-5-1-0.zip\",\"mod\":{\"name\":\"Mod A\"}}}," +
                             "{\"fileId\":12,\"optional\":true,\"version\":\"2\",\"file\":null}]}}}}";
                var ci = NexusCollections.Parse(gql, "tcgcardshopsimulator", "abc123", false);
                Console.WriteLine($"gql: {ci.Name} rev {ci.Revision} mods {ci.Mods.Count} first {ci.Mods[0].ModName} {ci.Mods[0].FileName}");
                if (args.Length > 2)
                {
                    var inst = new ModInstaller(args[1]);
                    foreach (string a in args.Skip(2))
                    {
                        var r = inst.Install(a, null, new Progress<string>(Console.WriteLine)).GetAwaiter().GetResult();
                        Console.WriteLine("installed: " + string.Join(", ", r.Select(x => x.Kind + " " + x.Name)));
                    }
                    foreach (var m in new ModLibrary(args[1]).Scan()) Console.WriteLine($"mod: {m.KindLabel} {m.Name} {m.Version} meta={(m.Meta != null)}");
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex);
                return 1;
            }
        }

        /// <summary>Prüft eine catalog.json samt der GitHub-Releases dahinter. Das Ergebnis steht in catalog-check.txt daneben.</summary>
        public static int CheckCatalog(string path)
        {
            var lines = new System.Collections.Generic.List<string>();
            int bad = 0;
            void Bad(string s) { bad++; lines.Add("FEHLER  " + s); }
            try
            {
                var c = Catalog.Parse(File.ReadAllText(path));
                foreach (string p in c.Problems) Bad(p);
                foreach (var e in c.Mods.Where(m => m.IsGitHub))
                {
                    try
                    {
                        var rel = GitHubReleases.GetLatest(e.GitHub, default).GetAwaiter().GetResult();
                        var asset = rel == null ? null : GitHubReleases.Pick(rel, e.Asset);
                        if (rel == null) Bad($"{e.Id}: {e.GitHub} hat keinen Release");
                        else if (asset == null) Bad($"{e.Id}: keine eindeutige Datei in {rel.Tag}: {string.Join(", ", rel.Assets.Select(a => a.Name))}");
                        else lines.Add($"ok      {e.Id}: {rel.Tag} {asset.Name}");
                    }
                    catch (Exception ex) { Bad($"{e.Id}: {ex.Message}"); }
                }
                lines.Add($"{c.Mods.Count} Einträge, {bad} Fehler");
            }
            catch (Exception ex) { Bad(ex.Message); }
            string text = string.Join(Environment.NewLine, lines);
            Console.WriteLine(text);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "catalog-check.txt"), text);
            return bad == 0 ? 0 : 1;
        }

        private sealed class NexusFileListProbe
        {
            public NexusFile[] files { get; set; }
        }
    }
}
