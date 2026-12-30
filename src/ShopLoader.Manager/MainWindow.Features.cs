using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Diagnose, Suche/Sortierung, Profile, Fehlersuche, Alle aktualisieren, Vorige Version, Mod-Einstellungen, Spielstände, Selbst-Update.</summary>
    public partial class MainWindow
    {
        private const int SavesTab = 4;
        private Diagnostics _diag;
        private readonly Dictionary<string, string> _updates = new Dictionary<string, string>();           // Mod-Key -> neue Version
        private readonly Dictionary<string, List<string>> _configPaths = new Dictionary<string, List<string>>();
        private readonly Dictionary<string, VersionBackups.Snapshot> _previous = new Dictionary<string, VersionBackups.Snapshot>();
        private bool _buildingProfiles;
        private SelfUpdater.Release _managerRelease;

        private void InitFeatures()
        {
            _vm.SortIndex = Math.Clamp(_settings.SortMode, 0, 3);
            _vm.UpdateRepo = _settings.UpdateRepo ?? SelfUpdater.DefaultRepo;
            _vm.AutoCheckManager = _settings.AutoCheckManagerUpdates;
            _vm.PropertyChanged += (_, e) =>
            {
                if (_loading) return;
                switch (e.PropertyName)
                {
                    case nameof(MainViewModel.SearchText):
                    case nameof(MainViewModel.OnlyProblems):
                        ApplyModFilter(); break;
                    case nameof(MainViewModel.SortIndex):
                        _settings.SortMode = _vm.SortIndex; _settings.Save(); ApplyModFilter(); break;
                    case nameof(MainViewModel.ProfileIndex):
                        if (!_buildingProfiles) SwitchProfile(); break;
                    case nameof(MainViewModel.SelectedTab):
                        if (_vm.SelectedTab == SavesTab) LoadSaves();
                        if (_vm.SelectedTab == CatalogTab && _catalog == null) _ = LoadCatalog(); break;
                    case nameof(MainViewModel.CatalogSearch):
                        ShowCatalog(); break;
                    case nameof(MainViewModel.AutoCheckManager):
                        _settings.AutoCheckManagerUpdates = _vm.AutoCheckManager; _settings.Save(); break;
                    case nameof(MainViewModel.UpdateRepo):
                        _settings.UpdateRepo = string.IsNullOrWhiteSpace(_vm.UpdateRepo) ? SelfUpdater.DefaultRepo : _vm.UpdateRepo.Trim(); _settings.Save(); break;
                }
            };
            ReloadCatalogButton.Click += async (_, _) => await LoadCatalog();
            CatalogHelpButton.Click += (_, _) => OpenUrl(Catalog.HelpUrl);
            SaveProfileButton.Click += async (_, _) => await SaveProfileAs();
            DeleteProfileButton.Click += async (_, _) => await DeleteProfile();
            UpdateAllButton.Click += async (_, _) => await UpdateAll();
            BisectButton.Click += async (_, _) => await StartBisect();
            BisectPlayButton.Click += (_, _) => Play();
            BisectStillButton.Click += (_, _) => AnswerBisect(true);
            BisectGoneButton.Click += (_, _) => AnswerBisect(false);
            BisectStopButton.Click += (_, _) => StopBisect(true);
            BisectDisableButton.Click += (_, _) => DisableCulprit();
            RefreshSavesButton.Click += (_, _) => LoadSaves();
            OpenSaveDirButton.Click += (_, _) => OpenPath(SaveBackups.SaveDir);
            OpenBackupDirButton.Click += (_, _) => OpenPath(new SaveBackups(_vm.GamePath ?? "").BackupRoot);
            CheckManagerUpdateButton.Click += async (_, _) => await CheckManagerUpdate(true);
            ApplyManagerUpdateButton.Click += async (_, _) => await ApplyManagerUpdate();
        }

        private async Task OnOpenedFeatures()
        {
            ShowBisect();
            if (_settings.AutoCheckManagerUpdates && (_settings.LastManagerUpdateCheck == null || DateTime.Now - _settings.LastManagerUpdateCheck.Value > TimeSpan.FromDays(1)))
                await CheckManagerUpdate(false);
        }

        // ------------------------------------------------------------------ Diagnose

        private void RunDiagnosis(string game, List<InstalledMod> mods)
        {
            _configPaths.Clear();
            _previous.Clear();
            try { _diag = Diagnostics.Run(game, mods); }
            catch (Exception ex) { _diag = null; Log("Diagnose fehlgeschlagen: " + ex.Message); }
            var lib = new ModLibrary(game);
            var versions = new VersionBackups(lib);
            foreach (var m in mods)
            {
                try { _configPaths[m.Key] = ConfigFile.FindFor(m, lib, _diag?.ByKey.GetValueOrDefault(m.Key)?.Plugins); } catch { }
                var snap = versions.Latest(m);
                if (snap != null) _previous[m.Key] = snap;
            }

            if (_diag == null) { _vm.DiagSummary = null; return; }
            var all = _diag.ByKey.Values.ToList();
            int ok = all.Count(x => x.Health is ModHealth.Ok or ModHealth.Content);
            int err = all.Count(x => x.Health == ModHealth.Error);
            int nl = all.Count(x => x.Health == ModHealth.NotLoaded);
            int warn = all.Count(x => x.Health == ModHealth.Warning);
            int fresh = all.Count(x => x.Health == ModHealth.NotStartedYet);
            var parts = new List<string>();
            DateTime? last = new[] { _diag.BepLogTime, _diag.ShopLogTime }.Where(t => t != null).DefaultIfEmpty(null).Max();
            if (last != null) parts.Add($"Letzter Spielstart: {last:dd.MM. HH:mm}");
            if (ok > 0) parts.Add($"{ok} laufen");
            if (err > 0) parts.Add($"{err} mit Fehlern");
            if (nl > 0) parts.Add($"{nl} nicht geladen");
            if (warn > 0) parts.Add($"{warn} mit Hinweis");
            if (fresh > 0) parts.Add($"{fresh} noch nicht gespielt");
            string text = string.Join("  ·  ", parts);
            if (_diag.GlobalHints.Count > 0) text = (text.Length > 0 ? text + "\n" : "") + string.Join("\n", _diag.GlobalHints);
            if (err + nl > 0) text += "\nTipp: \"Nur Probleme\" zeigt nur die betroffenen Mods. Mit \"Fehlersuche\" findest du heraus, welche Mod ein Problem im Spiel verursacht.";
            _vm.DiagSummary = mods.Count == 0 ? null : text;
            _vm.DiagBrush = err + nl > 0 ? Brushes2.Bad : warn > 0 ? Brushes2.Warn : Brushes2.Ok;
        }

        private ModItem MakeItem(InstalledMod m)
        {
            var item = new ModItem(m)
            {
                Diagnosis = _diag?.ByKey.GetValueOrDefault(m.Key),
                ConfigPaths = _configPaths.GetValueOrDefault(m.Key) ?? new List<string>(),
                Previous = _previous.GetValueOrDefault(m.Key),
            };
            if (_updates.TryGetValue(m.Key, out var v)) item.UpdateVersion = v;
            return item;
        }

        private static bool Matches(ModItem item, string q)
        {
            bool Has(string s) => s != null && s.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;
            return Has(item.Name) || Has(item.Description) || Has(item.Mod.Authors) || Has(item.CollectionsText) || Has(item.KindLabel) ||
                   Has(item.HealthText) || Has(item.Mod.Record?.Key) || item.Diagnosis?.Plugins.Any(p => Has(p.Name) || Has(p.Guid)) == true;
        }

        private static int HealthRank(ModHealth h) => h switch
        {
            ModHealth.Error => 0, ModHealth.NotLoaded => 1, ModHealth.Warning => 2, ModHealth.NotStartedYet => 3,
            ModHealth.Ok or ModHealth.Content => 4, ModHealth.Off => 6, _ => 5,
        };

        private List<ModItem> SortItems(List<ModItem> items)
        {
            var byName = StringComparer.CurrentCultureIgnoreCase;
            return _vm.SortIndex switch
            {
                1 => items.OrderByDescending(i => i.Mod.Meta?.InstalledAt ?? DateTime.MinValue).ThenBy(i => i.Name, byName).ToList(),
                2 => items.OrderBy(i => i.KindLabel).ThenBy(i => i.Name, byName).ToList(),
                3 => items.OrderBy(i => HealthRank(i.Health)).ThenBy(i => i.Name, byName).ToList(),
                _ => items.OrderBy(i => i.Name, byName).ToList(),
            };
        }

        // ------------------------------------------------------------------ Profile

        private void SyncActiveProfile(List<InstalledMod> mods)
        {
            var p = _settings.Profiles?.Find(x => x.Name == _settings.ActiveProfile);
            if (p != null && _settings.Bisect == null)
            {
                var on = mods.Where(m => m.Enabled).Select(m => m.Key).OrderBy(k => k).ToList();
                var known = mods.Select(m => m.Key).OrderBy(k => k).ToList();
                if (!on.SequenceEqual(p.On.OrderBy(k => k)) || !known.SequenceEqual(p.Known.OrderBy(k => k)))
                {
                    p.On = on; p.Known = known;
                    _settings.Save();
                }
            }
            BuildProfiles();
        }

        private void BuildProfiles()
        {
            _buildingProfiles = true;
            _settings.Profiles ??= new List<ModProfile>();
            _vm.Profiles.Clear();
            foreach (var p in _settings.Profiles) _vm.Profiles.Add(p.Name);
            int idx = _settings.Profiles.FindIndex(x => x.Name == _settings.ActiveProfile);
            _vm.ProfileIndex = -1;
            _vm.ProfileIndex = idx;
            _vm.HasActiveProfile = idx >= 0;
            _buildingProfiles = false;
        }

        private async Task SaveProfileAs()
        {
            string name = await Dialogs.Ask(this, "Neues Profil", "Name für die jetzige Mod-Auswahl (z. B. \"Ohne Texturen\" oder \"Nur Komfort-Mods\"):",
                _settings.ActiveProfile == null ? "Standard" : "");
            if (name == null) return;
            var mods = new ModLibrary(_vm.GamePath).Scan();
            _settings.Profiles.RemoveAll(p => p.Name == name);
            _settings.Profiles.Add(new ModProfile { Name = name, On = mods.Where(m => m.Enabled).Select(m => m.Key).ToList(), Known = mods.Select(m => m.Key).ToList() });
            _settings.ActiveProfile = name;
            _settings.Save();
            Log($"Profil \"{name}\" gespeichert ({mods.Count(m => m.Enabled)} Mods an). Ab jetzt merkt es sich jedes Ein- und Ausschalten.");
            BuildProfiles();
        }

        private async Task DeleteProfile()
        {
            var p = _settings.Profiles.Find(x => x.Name == _settings.ActiveProfile);
            if (p == null) return;
            if (!await Dialogs.Confirm(this, "Profil löschen", $"Profil \"{p.Name}\" löschen? Die Mods bleiben, wie sie gerade geschaltet sind.", "Löschen")) return;
            _settings.Profiles.Remove(p);
            _settings.ActiveProfile = null;
            _settings.Save();
            Log($"Profil \"{p.Name}\" gelöscht.");
            BuildProfiles();
        }

        private void SwitchProfile()
        {
            int idx = _vm.ProfileIndex;
            if (idx < 0 || idx >= _settings.Profiles.Count) return;
            var target = _settings.Profiles[idx];
            if (target.Name == _settings.ActiveProfile) return;
            try
            {
                if (_settings.Bisect != null) throw new InvalidOperationException("Während der Fehlersuche kann das Profil nicht gewechselt werden.");
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                var lib = new ModLibrary(_vm.GamePath);
                var mods = lib.Scan();
                SyncActiveProfile(mods);   // jetzigen Stand im alten Profil sichern
                var known = new HashSet<string>(target.Known);
                var on = new HashSet<string>(target.On);
                int changed = 0;
                foreach (var m in mods.Where(m => known.Contains(m.Key)))
                {
                    bool want = on.Contains(m.Key);
                    if (m.Enabled != want) { lib.SetEnabled(m, want); changed++; }
                }
                _settings.ActiveProfile = target.Name;
                _settings.Save();
                Log($"Profil \"{target.Name}\" aktiv ({changed} Mods umgeschaltet).");
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        // ------------------------------------------------------------------ Fehlersuche (Halbieren)

        private async Task StartBisect()
        {
            if (!Game.IsValidPath(_vm.GamePath)) return;
            if (Game.IsRunning()) { Log("Bitte zuerst das Spiel beenden."); return; }
            var mods = new ModLibrary(_vm.GamePath).Scan();
            int on = mods.Count(m => m.Enabled);
            int rounds = (int)Math.Ceiling(Math.Log2(Math.Max(2, on)));
            if (!await Dialogs.Confirm(this, "Fehlersuche",
                    $"Die Fehlersuche findet heraus, welche Mod ein Problem verursacht (Absturz, Fehler, seltsames Verhalten).\n\n" +
                    $"So geht's: Der Manager schaltet die Hälfte der {on} eingeschalteten Mods aus. Du startest das Spiel, prüfst, ob das Problem noch auftritt, " +
                    $"beendest das Spiel und klickst \"Problem ist noch da\" oder \"Problem ist weg\". Nach etwa {rounds} Runden steht die Mod fest.\n\n" +
                    "Am Ende (oder bei \"Beenden\") werden alle Mods wieder so geschaltet wie jetzt. Mods, die voneinander abhängen, bleiben zusammen.",
                    "Fehlersuche starten")) return;
            try
            {
                var plugins = mods.ToDictionary(m => m.Key, m => _diag?.ByKey.GetValueOrDefault(m.Key)?.Plugins ?? new List<PluginInfo>());
                _settings.Bisect = Core.Bisect.Start(mods, plugins);
                _settings.Save();
                ApplyBisect();
                Log("Fehlersuche gestartet.");
            }
            catch (Exception ex)
            {
                _settings.Bisect = null;
                Log("Fehler: " + ex.Message);
            }
            Refresh();
            ShowBisect();
        }

        private void ApplyBisect()
        {
            var st = _settings.Bisect;
            var lib = new ModLibrary(_vm.GamePath);
            var wanted = st.Culprit != null ? new HashSet<string>(st.OriginalOn) : Core.Bisect.WantedOn(st);
            var original = new HashSet<string>(st.OriginalOn);
            foreach (var m in lib.Scan().Where(m => original.Contains(m.Key)))
            {
                bool want = wanted.Contains(m.Key);
                if (m.Enabled != want) lib.SetEnabled(m, want);
            }
        }

        private string NamesOf(IEnumerable<string> keys)
        {
            var names = keys.Select(k => _allMods.FirstOrDefault(m => m.Key == k)?.Name ?? k.Substring(2)).ToList();
            return string.Join(", ", names);
        }

        private void ShowBisect()
        {
            var st = _settings.Bisect;
            _vm.BisectActive = st != null;
            if (st == null) return;
            if (st.Culprit != null)
            {
                _vm.BisectDone = true;
                _vm.BisectTitle = "Fehlersuche fertig";
                _vm.BisectText = st.Culprit.Count == 0
                    ? "Es blieb keine Mod übrig. Wahrscheinlich liegt das Problem nicht an einer Mod (oder es tritt nur manchmal auf)."
                    : (st.Culprit.Count == 1 ? $"Das Problem kommt von: {NamesOf(st.Culprit)}." : $"Das Problem kommt von dieser Gruppe (die Mods hängen voneinander ab): {NamesOf(st.Culprit)}.") +
                      " Alle anderen Mods sind wieder wie vorher geschaltet. Prüfe auf der Nexus-Seite der Mod, ob es ein Update gibt, oder schalte sie aus.\n" +
                      "Tritt das Problem auch auf, wenn alle Mods aus sind, liegt es nicht an einer Mod.";
                return;
            }
            _vm.BisectDone = false;
            int off = st.Off.Sum(g => g.Count), sus = st.Suspects.Sum(g => g.Count);
            _vm.BisectTitle = $"Fehlersuche: Runde {st.Round}, noch etwa {Core.Bisect.RoundsLeft(st)} Runde(n)";
            _vm.BisectText = $"{off} von {sus} verdächtigen Mods sind gerade ausgeschaltet. Starte das Spiel, prüfe, ob das Problem auftritt, beende das Spiel und sag dann Bescheid.";
        }

        private void AnswerBisect(bool stillThere)
        {
            var st = _settings.Bisect;
            if (st == null) return;
            if (Game.IsRunning()) { Log("Bitte zuerst das Spiel beenden, dann antworten."); return; }
            try
            {
                Core.Bisect.Answer(st, stillThere);
                _settings.Save();
                ApplyBisect();
                if (st.Culprit != null) Log("Fehlersuche fertig: " + (st.Culprit.Count > 0 ? NamesOf(st.Culprit) : "keine Mod gefunden") + ". Alle Mods sind wieder wie vorher.");
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
            ShowBisect();
        }

        private void StopBisect(bool restore)
        {
            var st = _settings.Bisect;
            if (st == null) return;
            try
            {
                if (restore && st.Culprit == null)
                {
                    if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                    st.Culprit = new List<string>();
                    ApplyBisect();
                    Log("Fehlersuche beendet, alle Mods sind wieder wie vorher.");
                }
                _settings.Bisect = null;
                _settings.Save();
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
            ShowBisect();
        }

        private void DisableCulprit()
        {
            var st = _settings.Bisect;
            if (st?.Culprit == null) return;
            try
            {
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                var lib = new ModLibrary(_vm.GamePath);
                var keys = new HashSet<string>(st.Culprit);
                foreach (var m in lib.Scan().Where(m => keys.Contains(m.Key) && m.Enabled)) lib.SetEnabled(m, false);
                Log($"Ausgeschaltet: {NamesOf(st.Culprit)}.");
                _settings.Bisect = null;
                _settings.Save();
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
            ShowBisect();
        }

        // ------------------------------------------------------------------ Updates und ältere Versionen

        private async Task UpdateAll()
        {
            var todo = _allMods.Where(m => _updates.ContainsKey(m.Key) && (m.Meta?.NexusModId != null || m.Meta?.GitHubRepo != null)).ToList();
            if (todo.Count == 0) return;
            if (!await Dialogs.Confirm(this, "Alle aktualisieren",
                    $"{todo.Count} Mods aktualisieren?\n\n{string.Join("\n", todo.Select(m => $"• {m.Name}: v{m.Version?.TrimStart('v', 'V')} → v{_updates[m.Key].TrimStart('v', 'V')}"))}\n\n" +
                    "Die alten Versionen werden gesichert, über \"Zurück auf ...\" kommst du jederzeit zurück. " +
                    (todo.Any(m => m.Meta.GitHubRepo == null) ? "Mit kostenlosem Nexus-Konto öffnet sich für jede Nexus-Mod die Nexus-Seite, dort wie gewohnt klicken." : ""), "Aktualisieren")) return;
            foreach (var m in todo)
            {
                if (m.Meta.GitHubRepo != null) { await InstallFromGitHub(EntryFor(m), false); continue; }
                _updates.Remove(m.Key);
                await InstallFromLink(NexusLink.ForMod(m.Meta.NexusGame ?? Game.NexusDomain, m.Meta.NexusModId.Value));
            }
            _vm.UpdateCount = _updates.Count;
            Refresh();
        }

        private async void OnRollbackMod(object sender, RoutedEventArgs e)
        {
            var item = ItemOf(sender);
            if (item?.Previous == null) return;
            if (!await Dialogs.Confirm(this, "Vorige Version", $"\"{item.Name}\" auf {item.Previous.Label} zurücksetzen?\n\nDie jetzige Version wird dabei gesichert, du kannst also wieder zurückwechseln.", "Zurücksetzen")) return;
            try
            {
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                string label = new VersionBackups(new ModLibrary(_vm.GamePath)).Restore(item.Mod);
                _updates.Remove(item.Mod.Key);
                Log($"{item.Name} ist zurück auf {label}.");
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        // ------------------------------------------------------------------ Mod-Einstellungen

        private async void OnModSettings(object sender, RoutedEventArgs e)
        {
            var item = ItemOf(sender);
            if (item == null || !item.HasConfig) return;
            var files = new List<ConfigFile>();
            foreach (string p in item.ConfigPaths)
            {
                try { files.Add(ConfigFile.Load(p)); }
                catch (Exception ex) { Log($"{Path.GetFileName(p)} konnte nicht gelesen werden: {ex.Message}"); }
            }
            if (files.Count == 0) return;
            var w = new ConfigWindow(item.Name, files, Game.IsRunning());
            await w.ShowDialog(this);
            if (w.Saved) Log($"Einstellungen von {item.Name} gespeichert. Sie gelten beim nächsten Spielstart.");
        }

        // ------------------------------------------------------------------ Spielstände

        private void LoadSaves()
        {
            _vm.Saves.Clear();
            if (!Game.IsValidPath(_vm.GamePath)) { _vm.NoSaves = true; return; }
            var sb = new SaveBackups(_vm.GamePath);
            foreach (var b in sb.List())
            {
                var buttons = b.Slots.Select(s => new SaveSlotVM { Backup = b, Slot = s }).ToList();
                if (b.Slots.Count > 1) buttons.Add(new SaveSlotVM { Backup = b, Slot = null });
                _vm.Saves.Add(new SaveBackupVM { Backup = b, Buttons = buttons });
            }
            _vm.NoSaves = _vm.Saves.Count == 0;
            string dir = SaveBackups.SaveDir;
            var live = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "savedGames_Release*").Select(f => (Slot: SaveBackups.SlotOf(Path.GetFileName(f)), Time: File.GetLastWriteTime(f)))
                    .Where(x => x.Slot != null).GroupBy(x => x.Slot.Value).OrderBy(g => g.Key).Select(g => $"Spielstand {g.Key} (zuletzt gespeichert {g.Max(x => x.Time):dd.MM. HH:mm})").ToList()
                : new List<string>();
            _vm.SavesInfo = "TheosModLoader sichert deine Spielstände bei jedem Spielstart (die letzten 10). Beim Zurückholen wird der jetzige Stand vorher gesichert, es geht also nichts verloren. " +
                            "Das Spiel muss dafür beendet sein.\n" + (live.Count > 0 ? "Jetzt im Spiel: " + string.Join(", ", live) : "Im Spielstand-Ordner liegen noch keine Spielstände.");
        }

        private async void OnRestoreSave(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not SaveSlotVM slot) return;
            string what = slot.Slot == null ? "alle Spielstände" : $"Spielstand {slot.Slot}";
            if (!await Dialogs.Confirm(this, "Spielstand zurückholen",
                    $"{what} auf den Stand vom {slot.Backup.Time:dd.MM.yyyy HH:mm} zurücksetzen?\n\nDer jetzige Stand wird vorher gesichert und erscheint danach oben in der Liste.", "Zurückholen")) return;
            try
            {
                var sb = new SaveBackups(_vm.GamePath);
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                string safety = sb.SafetyBackup();
                int n = sb.Restore(slot.Backup, slot.Slot);
                Log($"{what} zurückgeholt ({n} Dateien)." + (safety != null ? " Vorheriger Stand gesichert." : ""));
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            LoadSaves();
        }

        // ------------------------------------------------------------------ Selbst-Update

        private async Task CheckManagerUpdate(bool verbose)
        {
            if (NexusAccess.Enabled)
            {
                // Sonst wuerde die Testfassung durch die oeffentliche ersetzt
                _vm.ManagerUpdateText = "Das ist eine Testfassung mit Nexus-Zugang. Sie aktualisiert sich nicht selbst.";
                return;
            }
            try
            {
                var up = new SelfUpdater(_settings.UpdateRepo);
                var rel = await up.GetLatest(CancellationToken.None);
                _settings.LastManagerUpdateCheck = DateTime.Now;
                _settings.Save();
                if (rel == null)
                {
                    _managerRelease = null;
                    _vm.ManagerUpdateAvailable = false;
                    _vm.ManagerUpdateText = $"Noch keine Veröffentlichung gefunden ({_settings.UpdateRepo}). Zuletzt gesucht: {DateTime.Now:dd.MM. HH:mm}.";
                    if (verbose) Log("Manager-Update: noch keine Veröffentlichung vorhanden.");
                    return;
                }
                if (rel.Version > SelfUpdater.Current)
                {
                    _managerRelease = rel;
                    _vm.ManagerUpdateAvailable = true;
                    _vm.ManagerUpdateButton = $"Auf {rel.Version.ToString(3)} aktualisieren";
                    _vm.ManagerUpdateText = $"Neue Version {rel.Version.ToString(3)} verfügbar." + (string.IsNullOrWhiteSpace(rel.Notes) ? "" : "\n" + Shorten(rel.Notes, 600));
                    Log($"Neuer Manager verfügbar: Version {rel.Version.ToString(3)} (Einstellungen > Manager-Updates).");
                }
                else
                {
                    _managerRelease = null;
                    _vm.ManagerUpdateAvailable = false;
                    _vm.ManagerUpdateText = $"Der Manager ist aktuell (neueste Version {rel.Version.ToString(3)}). Zuletzt gesucht: {DateTime.Now:dd.MM. HH:mm}.";
                    if (verbose) Log("Der Manager ist aktuell.");
                }
            }
            catch (Exception ex)
            {
                _vm.ManagerUpdateText = "Suche fehlgeschlagen: " + ex.Message;
                if (verbose) Log("Manager-Update: Suche fehlgeschlagen: " + ex.Message);
            }
        }

        private static string Shorten(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + " ...";

        private async Task ApplyManagerUpdate()
        {
            var rel = _managerRelease;
            if (rel == null) return;
            if (!await Dialogs.Confirm(this, "Manager aktualisieren", $"Auf Version {rel.Version.ToString(3)} aktualisieren? Der Manager startet danach neu.", "Aktualisieren")) return;
            _vm.Busy = true;
            _vm.BusyText = "Manager wird aktualisiert ...";
            try
            {
                SaveCollection();
                await new SelfUpdater(_settings.UpdateRepo).Apply(rel, LogSink(), CancellationToken.None);
                SelfUpdater.RestartIntoNew();
                (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            }
            catch (Exception ex)
            {
                Log("Manager-Update fehlgeschlagen: " + ex.Message);
            }
            finally
            {
                _vm.Busy = false;
                _vm.BusyText = "";
            }
        }
    }
}
