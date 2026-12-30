using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ShopLoader.Manager.Core;
using ShopLoader.Shared;

namespace ShopLoader.Manager
{
    /// <summary>Prüft die Spielstand-Sicherungen in einem Wegwerf-Ordner: TheosModLoader --test-saves</summary>
    internal static class SaveTest
    {
        private static int _bad;

        private static void Check(string what, bool ok)
        {
            Console.WriteLine((ok ? "ok      " : "FEHLER  ") + what);
            if (!ok) _bad++;
        }

        private static bool Throws(Action a)
        {
            try { a(); return false; }
            catch (Exception) { return true; }
        }

        public static int Run()
        {
            _bad = 0;
            foreach (var (rel, slot) in new (string, int?)[]
            {
                ("savedGames_Release0.json", 0), ("savedGames_Release3.gd", 3), ("savedGames_ReleaseBackupFile2.json", 2), ("savedGames_KeybindSetting.gd", null),
                ("Basement_Save1.json", 1), ("CardBay_station_slot0.json", 0), ("EnhancedPrefabLoader_3.json", 3), ("EnhancedPrefabLoader_enum_values.json", null),
                ("EnhancedPrefabLoader_enum_values.bak.json", null), ("OneSideTables_Tables1.json", 1), ("CollectionTracker/ct_save_0_backup.txt", 0),
                ("CustomerLoyalty/Slot1.backup.xml", 1), ("EnhancedBinder/favorites.slot3.txt", 3), ("QOLGradingCompany/company_1.json.bak", 1),
                ("TVScales/tv_channels.txt", null), ("ShopLoader/slot2.json", 2), ("ShopLoader/slot0.nicht-geladen-2026-12-20_21-51-42.json", null),
                ("FurnitureOverhaulClaw/03dea049d652146347efe0207db60532edcd4bbdf106bb33c482c771a82ce841.json", null), ("Mod/config_v2.json", null), ("Mod/slot_2/data.bin", 2), ("Mod/save12.json", null),
            }) Check($"Platz von {rel}", SaveFiles.SlotOf(rel) == slot);
            Check("Logs bleiben draußen", !SaveFiles.Include("Player.log") && !SaveFiles.Include("Unity/a/values") && !SaveFiles.Include("steam_autocloud.vdf"));

            string tmp = Path.Combine(Path.GetTempPath(), "tml-saves-" + Guid.NewGuid().ToString("N"));
            string save = Path.Combine(tmp, "save"), game = Path.Combine(tmp, "game");
            string old = Environment.GetEnvironmentVariable("SHOPLOADER_SAVEDIR");
            try
            {
                Environment.SetEnvironmentVariable("SHOPLOADER_SAVEDIR", save);
                Directory.CreateDirectory(Path.Combine(save, "Mod"));
                Directory.CreateDirectory(Path.Combine(save, "ShopLoader"));
                void W(string rel, string text) => File.WriteAllText(Path.Combine(save, rel), text);
                string R(string rel) => File.Exists(Path.Combine(save, rel)) ? File.ReadAllText(Path.Combine(save, rel)) : null;
                string Json(int day) => "{\"m_SaveIndex\":1,\"m_PlayerName\":\"Po\\\"ké\",\"m_CoinAmount\":12.5,\"m_CoinAmountDouble\":1234567.89,\"m_CurrentDay\":" + day + ",\"m_ShopLevel\":11}";
                W("savedGames_Release0.json", Json(9)); W("savedGames_Release1.json", Json(4)); W("savedGames_Release1.gd", "gd-alt");
                W("Mod/data_1.json", "mod1-alt"); W("Mod/data_0.json", "mod0-alt"); W("Mod/ids.json", "ids-alt"); W("Mod/verloren.json", "gemeinsam"); W("ShopLoader/slot1.json", "karten-alt"); W("Player.log", "x");

                var sb = new SaveBackups(game);
                sb.Create("Vor: dem/Umbau ");
                var b = sb.List().Single();
                Check("Name wird gesäubert", b.Note == "Vor dem Umbau");
                Check("Plätze erkannt", b.Slots.SequenceEqual(new[] { 0, 1 }));
                var info = SaveInfo.FromBackup(b)[1];
                Check("Tag, Level, Geld, Name", info.Day == 5 && info.Level == 12 && info.Money == 1234567.89 && info.Shop == "Po\"ké");
                Check("Kennzeichen passt", SaveFiles.ReadFingerprint(b.Path) == SaveFiles.Fingerprint(save));

                W("savedGames_Release1.json", Json(50)); W("savedGames_Release0.json", Json(60)); W("savedGames_ReleaseBackupFile1.json", "neu"); W("Mod/data_1.json", "mod1-neu");
                W("Mod/data_0.json", "mod0-neu"); W("Mod/ids.json", "ids-neu"); W("Mod/extra_1.json", "kam später"); W("ShopLoader/slot1.json", "karten-neu"); File.Delete(Path.Combine(save, "Mod/verloren.json"));
                Check("Kennzeichen ändert sich", SaveFiles.ReadFingerprint(b.Path) != SaveFiles.Fingerprint(save));
                sb.Restore(b, 1);
                Check("Platz 1 ist alt", R("savedGames_Release1.json") == Json(4) && R("Mod/data_1.json") == "mod1-alt" && R("ShopLoader/slot1.json") == "karten-alt");
                Check("Spätere Dateien von Platz 1 sind weg", R("savedGames_ReleaseBackupFile1.json") == null && R("Mod/extra_1.json") == null);
                Check("Platz 0 bleibt neu", R("savedGames_Release0.json") == Json(60) && R("Mod/data_0.json") == "mod0-neu");
                Check("Gemeinsame Dateien bleiben, fehlende kommen zurück", R("Mod/ids.json") == "ids-neu" && R("Mod/verloren.json") == "gemeinsam");
                var safety = sb.List().First(x => x.Note == SaveBackups.SafetyNote);
                sb.Restore(safety, null);
                Check("Wiederherstellung lässt sich rückgängig machen", R("savedGames_Release1.json") == Json(50) && R("Mod/extra_1.json") == "kam später" && R("savedGames_ReleaseBackupFile1.json") == "neu");
                Check("Fremder Platz wird abgelehnt", Throws(() => sb.Restore(b, 2)));

                // Alte Ordner-Sicherung
                string dir = Path.Combine(sb.BackupRoot, "2026-01-02_03-04-05");
                Directory.CreateDirectory(Path.Combine(dir, "ShopLoader"));
                File.WriteAllText(Path.Combine(dir, "savedGames_Release1.json"), Json(1));
                File.WriteAllText(Path.Combine(dir, "ShopLoader", "slot1.json"), "karten-ganz-alt");
                var legacy = sb.List().Last();
                sb.Restore(legacy, 1);
                Check("Alter Ordner: Spielstand zurück, Mod-Dateien unberührt", R("savedGames_Release1.json") == Json(1) && R("ShopLoader/slot1.json") == "karten-ganz-alt" && R("Mod/data_1.json") == "mod1-neu" && R("savedGames_Release1.gd") == null);
                sb.Rename(legacy, "Mein alter Stand");
                Check("Ordner umbenannt", sb.List().Last().Note == "Mein alter Stand");

                // Kaputte und böse Dateien
                string bad = Path.Combine(sb.BackupRoot, "2026-02-02_02-02-02.zip");
                File.WriteAllText(bad, "kein zip");
                var broken = new System.Collections.Generic.List<string>();
                sb.List(broken);
                Check("Kaputte ZIP wird gemeldet", broken.Count == 1);
                File.Delete(bad);
                string evil = Path.Combine(tmp, "evil.zip");
                using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
                    foreach (string n in new[] { "savedGames_Release1.json", "../../raus_1.json" })
                        using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write(Json(2));
                sb.Import(evil);
                string before = R("savedGames_Release1.json");
                var imported = sb.List().First(x => x.Note == "evil");
                Check("Pfade nach draußen werden abgelehnt", Throws(() => sb.Restore(imported, 1)) && !File.Exists(Path.Combine(tmp, "raus_1.json")) && R("savedGames_Release1.json") == before);
                sb.Delete(imported);
                Check("Gelöscht", sb.List().All(x => x.Note != "evil"));

                // Aufräumen
                foreach (int i in Enumerable.Range(10, 12)) File.Copy(b.Path, Path.Combine(sb.BackupRoot, $"2026-03-{i}_00-00-00.zip"));
                SaveFiles.Prune(sb.BackupRoot, null, 10);
                var left = sb.List();
                Check("Aufräumen trifft nur automatische", left.Count(x => x.Note == null) == 10 && left.Any(x => x.Note == "Vor dem Umbau") && left.Any(x => x.Note == "Mein alter Stand") && left.All(x => x.Note != null || x.Time.Day >= 12));
                sb.Keep = 50;
                Check("Anzahl gemerkt", sb.Keep == 50);
                Check("Keine Reste", !Directory.GetFiles(sb.BackupRoot, "*.tmp").Any() && !Directory.Exists(Path.Combine(sb.BackupRoot, ".zurueckholen")));
            }
            catch (Exception ex)
            {
                _bad++;
                Console.WriteLine(ex);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SHOPLOADER_SAVEDIR", old);
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
            Console.WriteLine(_bad == 0 ? "Alles in Ordnung" : _bad + " Fehler");
            return _bad == 0 ? 0 : 1;
        }
    }
}
