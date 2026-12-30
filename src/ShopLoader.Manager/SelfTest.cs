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

        private sealed class NexusFileListProbe
        {
            public NexusFile[] files { get; set; }
        }
    }
}
