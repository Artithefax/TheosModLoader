using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm = new MainViewModel();
        private readonly Settings _settings = Settings.Load();
        private readonly SemaphoreSlim _queue = new SemaphoreSlim(1, 1);
        private readonly DownloadWatcher _watcher = new DownloadWatcher();
        private readonly string[] _startArgs;
        private const int SettingsTab = 3;
        private DispatcherTimer _clipTimer;
        private string _lastClip;
        private bool _clipPrimed;
        private string _appId;
        private bool _loading = true;

        public MainWindow() : this(new string[0]) { }

        public MainWindow(string[] args)
        {
            _startArgs = args ?? new string[0];
            InitializeComponent();
            DataContext = _vm;

            _vm.AutoInstall = _settings.InstallCopiedLinks;
            _vm.WatchDownloads = _settings.WatchDownloads;
            _nexusAuth = new NexusAuth(_settings.LoadNexusSession(), s => Dispatcher.UIThread.Post(() =>
            {
                _settings.SaveNexusSession(s);
                _settings.Save();
                UpdateNexusChip();
            }));
            _vm.PropertyChanged += (_, e) =>
            {
                if (_loading) return;
                if (e.PropertyName == nameof(MainViewModel.ModFilterIndex) && !_buildingFilters) ApplyModFilter();
                if (e.PropertyName == nameof(MainViewModel.AutoInstall)) { _settings.InstallCopiedLinks = _vm.AutoInstall; _settings.Save(); }
                if (e.PropertyName == nameof(MainViewModel.WatchDownloads)) { _settings.WatchDownloads = _vm.WatchDownloads; _settings.Save(); }
            };

            PlayButton.Click += (_, _) => Play();
            InstallLinkButton.Click += async (_, _) => await InstallFromText(_vm.LinkText, false);
            LinkBox.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await InstallFromText(_vm.LinkText, false); };
            InstallFileButton.Click += async (_, _) => await PickAndInstallFile();
            RescanButton.Click += (_, _) => Refresh();
            ToggleAllButton.Click += (_, _) => ToggleAllMods();
            CheckUpdatesButton.Click += async (_, _) => await CheckUpdates();
            OpenModsButton.Click += (_, _) => OpenPath(Path.Combine(_vm.GamePath ?? "", "Mods"));
            BrowseGameButton.Click += async (_, _) => await BrowseGame();
            LocateGameButton.Click += (_, _) => LocateGame(true);
            NexusSignInButton.Click += async (_, _) => await NexusSignIn();
            NexusSignOutButton.Click += (_, _) => { _nexusAuth.SignOut(); Log("Nexus: abgemeldet. Den Zugriff ganz entziehen kannst du in deinem Nexus-Konto."); };
            RegisterNxmButton.Click += (_, _) => RegisterNxm();
            UnregisterNxmButton.Click += (_, _) => UnregisterNxm();
            InstallLoaderButton.Click += async (_, _) => await Run("TheosModLoader wird installiert", (log, ct) => new LoaderSetup(_vm.GamePath).InstallShopLoader(log, ct));
            UninstallLoaderButton.Click += async (_, _) => await Run("TheosModLoader wird entfernt", (log, ct) => { new LoaderSetup(_vm.GamePath).UninstallShopLoader(log); return Task.CompletedTask; });
            InstallBepButton.Click += async (_, _) => await Run("BepInEx wird installiert", (log, ct) => new LoaderSetup(_vm.GamePath).InstallBepInEx(log, ct));
            BepToggle.Click += (_, _) => ToggleBepInEx();
            OpenLogButton.Click += (_, _) => OpenPath(Path.Combine(_vm.GamePath ?? "", "ShopLoader", "logs", "latest.log"));
            OpenBepLogButton.Click += (_, _) => OpenPath(Path.Combine(_vm.GamePath ?? "", "BepInEx", "LogOutput.log"));

            AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.Data.Contains(DataFormats.Files) || e.Data.Contains(DataFormats.Text) ? DragDropEffects.Copy : DragDropEffects.None);
            AddHandler(DragDrop.DropEvent, async (_, e) => await OnDrop(e));

            _watcher.Progress += (name, bytes) => Dispatcher.UIThread.Post(() =>
            {
                var src = WaitingSourceFor(name);
                var item = src?.NexusFileId == null ? null : _vm.Collection?.Items.FirstOrDefault(i => i.Entry.FileId == src.NexusFileId);
                if (item != null && item.State == CollectionItemState.WaitingForWebsite) item.DownloadNote = $"Download läuft: {bytes / (1024 * 1024)} MB";
            });
            _watcher.FileReady += (path, source) => Dispatcher.UIThread.Post(async () =>
            {
                Log($"Download fertig: {Path.GetFileName(path)}");
                await InstallFile(path, source);
            });

            SingleInstance.MessageReceived += msg => Dispatcher.UIThread.Post(async () =>
            {
                BringToFront();
                if (msg != "ACTIVATE") await InstallFromText(msg, false);
            });
            SingleInstance.StartServer();

            InitFeatures();
            Opened += async (_, _) => await OnOpened();
            Closed += (_, _) => { SaveCollection(); _watcher.Dispose(); };
        }

        // ------------------------------------------------------------------ Start

        private async Task OnOpened()
        {
            if (!Game.IsValidPath(_settings.GamePath)) LocateGame(false);
            else _vm.GamePath = _settings.GamePath;
            Refresh();
            _loading = false;
            ParallelBox.SelectedIndex = Math.Clamp(_settings.ParallelDownloads, 1, 6) - 1;
            if (NexusAccess.Enabled) try { RestoreCollection(); } catch (Exception ex) { Log("Gemerkte Kollektion konnte nicht geladen werden: " + ex.Message); }
            await AutoUpdateLoader();
            await MigrateLegacyMods();
            Log($"TheosModLoader {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)} gestartet.");

            // Ist noch kein Programm oder eine aeltere EXE dieses Managers fuer nxm-Links eingetragen, uebernimmt der Manager das (aendert nichts an Vortex & Co.)
            if (NexusAccess.Enabled && OperatingSystem.IsWindows() && (NxmProtocol.CurrentCommand() == null || NxmProtocol.PointsToOlderManager()))
            {
                try { NxmProtocol.Register(); Log("\"Mod Manager Download\" auf Nexus öffnet ab jetzt diesen Manager."); Refresh(); }
                catch { /* dann eben per Knopf */ }
            }

            // Nur die gespeicherten Angaben zeigen: ohne Klick geht keine Anfrage an Nexus
            UpdateNexusChip();

            _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _clipTimer.Tick += async (_, _) => await PollClipboard();
            if (NexusAccess.Enabled) _clipTimer.Start();

            await OnOpenedFeatures();
            if (_startArgs.Length > 0) await InstallFromText(_startArgs[0], false);
        }

        private void LocateGame(bool verbose)
        {
            var (path, appId) = Game.Locate();
            if (path != null)
            {
                _settings.GamePath = path;
                _settings.Save();
                _vm.GamePath = path;
                _appId = appId;
                Log("Spiel gefunden: " + path);
            }
            else if (verbose || string.IsNullOrEmpty(_vm.GamePath))
            {
                Log("Spiel nicht gefunden. Bitte unter Einstellungen > Spielordner auswählen.");
                _vm.SelectedTab = SettingsTab;
            }
            Refresh();
        }

        private async Task BrowseGame()
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Ordner von TCG Card Shop Simulator wählen", AllowMultiple = false });
            string path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return;
            if (!Game.IsValidPath(path))
            {
                Log($"In diesem Ordner liegt kein \"{Game.ExeName}\".");
                return;
            }
            _settings.GamePath = path;
            _settings.Save();
            _vm.GamePath = path;
            _appId = Game.FindAppIdFor(path);
            Refresh();
        }

        // ------------------------------------------------------------------ Anzeige

        private void Refresh()
        {
            string game = _vm.GamePath;
            bool ok = Game.IsValidPath(game);
            _vm.GameStatus = ok ? "Spiel gefunden" : "Spiel nicht gefunden";
            _vm.GameBrush = ok ? Brushes2.Ok : Brushes2.Bad;
            _vm.Mods.Clear();
            if (!ok)
            {
                _vm.LoaderStatus = "TheosModLoader: -";
                _vm.BepStatus = "BepInEx: -";
                _vm.ModsHeader = "Mods";
                _vm.NoMods = true;
                return;
            }
            _appId ??= Game.FindAppIdFor(game);

            var setup = new LoaderSetup(game);
            var installed = setup.InstalledVersion;
            var payload = LoaderSetup.PayloadVersion;
            if (installed == null || !setup.HasDoorstop)
            {
                _vm.LoaderStatus = "TheosModLoader fehlt";
                _vm.LoaderBrush = Brushes2.Bad;
                _vm.LoaderDetail = "TheosModLoader ist nicht installiert. Ohne ihn laufen keine Mods." + (payload != null ? $" Mitgeliefert: Version {payload.ToString(3)}." : "");
            }
            else if (setup.DoorstopPointsElsewhere)
            {
                _vm.LoaderStatus = "TheosModLoader nicht aktiv";
                _vm.LoaderBrush = Brushes2.Warn;
                _vm.LoaderDetail = "doorstop_config.ini startet etwas anderes (z. B. BepInEx direkt). \"Installieren / aktualisieren\" stellt das richtig, BepInEx läuft danach über TheosModLoader weiter.";
            }
            else if (payload != null && installed < payload)
            {
                _vm.LoaderStatus = $"TheosModLoader {installed.ToString(3)} (Update)";
                _vm.LoaderBrush = Brushes2.Warn;
                _vm.LoaderDetail = $"Installiert: {installed.ToString(3)}. Neuer im Manager: {payload.ToString(3)}.";
            }
            else
            {
                _vm.LoaderStatus = $"TheosModLoader {installed.ToString(3)}";
                _vm.LoaderBrush = Brushes2.Ok;
                _vm.LoaderDetail = $"Installiert: Version {installed.ToString(3)}. Log: ShopLoader\\logs\\latest.log";
            }

            _vm.BepInstalled = setup.BepInExInstalled;
            _vm.BepEnabled = setup.BepInExEnabled;
            if (!setup.BepInExInstalled)
            {
                _vm.BepStatus = "BepInEx: nicht installiert";
                _vm.BepBrush = Brushes2.Off;
                _vm.BepDetail = "Wird automatisch installiert, sobald du eine BepInEx-Mod installierst. TheosModLoader startet BepInEx dann mit.";
            }
            else
            {
                string v = setup.BepInExVersion?.ToString() ?? "?";
                _vm.BepStatus = setup.BepInExEnabled ? $"BepInEx {v}" : "BepInEx aus";
                _vm.BepBrush = setup.BepInExEnabled ? Brushes2.Ok : Brushes2.Off;
                _vm.BepDetail = $"BepInEx {v} ist installiert und wird " + (setup.BepInExEnabled ? "von TheosModLoader mitgestartet." : "derzeit nicht gestartet.");
            }

            _vm.NxmDetail = NxmProtocol.IsRegistered()
                ? "Der Knopf \"Mod Manager Download\" auf Nexus öffnet diesen Manager."
                : "Der Knopf \"Mod Manager Download\" auf Nexus öffnet derzeit " + (NxmProtocol.CurrentCommand() != null ? "ein anderes Programm." : "noch kein Programm.");

            var mods = new ModLibrary(game).Scan();
            _allMods = mods;
            ShowCatalog();
            RunDiagnosis(game, mods);
            SyncActiveProfile(mods);
            BuildModFilters(mods);
            ApplyModFilter();
            _vm.ModsHeader = $"Mods ({mods.Count})";
            _vm.UpdateCount = _updates.Count(kv => mods.Exists(m => m.Key == kv.Key));
            _vm.NoMods = mods.Count == 0;
            bool anyOn = mods.Exists(m => m.Enabled);
            _vm.AllToggleText = anyOn ? "Alle ausschalten" : "Alle einschalten";
            _vm.AllToggleTip = anyOn
                ? "Schaltet alle Mods aus, zum Beispiel um ohne Mods zu spielen. Der Manager merkt sich, welche an waren."
                : (_settings.ModsOnBeforeAllOff?.Count > 0
                    ? "Schaltet die Mods wieder ein, die vor \"Alle ausschalten\" an waren."
                    : "Schaltet alle Mods ein.");
        }

        private List<InstalledMod> _allMods = new List<InstalledMod>();
        private readonly List<string> _filterSlugs = new List<string>();   // parallel zu ModFilters, null = alle, "" = ohne Kollektion
        private bool _buildingFilters;

        private void BuildModFilters(List<InstalledMod> mods)
        {
            string current = _vm.ModFilterIndex >= 0 && _vm.ModFilterIndex < _filterSlugs.Count ? _filterSlugs[_vm.ModFilterIndex] : null;
            var cols = new List<CollectionRef>();
            foreach (var m in mods)
                foreach (var c in m.Meta?.AllCollections() ?? new List<CollectionRef>())
                {
                    var e = cols.Find(x => x.Slug == c.Slug);
                    if (e == null) cols.Add(c);
                    else if (string.IsNullOrEmpty(e.Name)) e.Name = c.Name;
                }
            cols.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));

            _buildingFilters = true;
            _vm.ModFilters.Clear();
            _filterSlugs.Clear();
            _vm.ModFilters.Add($"Alle Mods ({mods.Count})"); _filterSlugs.Add(null);
            foreach (var c in cols)
            {
                int n = mods.Count(m => m.Meta?.AllCollections().Exists(x => x.Slug == c.Slug) == true);
                _vm.ModFilters.Add($"{c.DisplayName} ({n})"); _filterSlugs.Add(c.Slug);
            }
            int without = mods.Count(m => (m.Meta?.AllCollections().Count ?? 0) == 0);
            if (cols.Count > 0 && without > 0) { _vm.ModFilters.Add($"Ohne Kollektion ({without})"); _filterSlugs.Add(""); }
            int idx = _filterSlugs.IndexOf(current);
            _vm.ModFilterIndex = -1;   // erzwingt die Benachrichtigung, sonst bleibt die Auswahl nach Clear() leer
            _vm.ModFilterIndex = idx < 0 ? 0 : idx;
            _vm.HasModFilters = cols.Count > 0;
            _buildingFilters = false;
        }

        private void ApplyModFilter()
        {
            string slug = _vm.ModFilterIndex >= 0 && _vm.ModFilterIndex < _filterSlugs.Count ? _filterSlugs[_vm.ModFilterIndex] : null;
            string q = _vm.SearchText?.Trim();
            var items = new List<ModItem>();
            foreach (var m in _allMods)
            {
                var cols = m.Meta?.AllCollections() ?? new List<CollectionRef>();
                bool show = slug == null || (slug == "" ? cols.Count == 0 : cols.Exists(x => x.Slug == slug));
                if (!show) continue;
                var item = MakeItem(m);
                if (_vm.OnlyProblems && !item.IsProblem) continue;
                if (!string.IsNullOrEmpty(q) && !Matches(item, q)) continue;
                items.Add(item);
            }
            items = SortItems(items);
            _vm.Mods.Clear();
            foreach (var it in items) _vm.Mods.Add(it);
            _vm.ListNote = items.Count == _allMods.Count || _allMods.Count == 0 ? null : $"{items.Count} von {_allMods.Count} Mods angezeigt.";
        }

        private void Log(string text)
        {
            _vm.Activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
            while (_vm.Activity.Count > 200) _vm.Activity.RemoveAt(_vm.Activity.Count - 1);
        }

        private IProgress<string> LogSink() => new Progress<string>(Log);

        // ------------------------------------------------------------------ Abläufe

        private async Task Run(string title, Func<IProgress<string>, CancellationToken, Task> work)
        {
            if (!Game.IsValidPath(_vm.GamePath))
            {
                Log("Zuerst den Spielordner einstellen.");
                _vm.SelectedTab = SettingsTab;
                return;
            }
            await _queue.WaitAsync();
            _vm.Busy = true;
            _vm.BusyText = title + " ...";
            try
            {
                await work(LogSink(), CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            finally
            {
                _vm.Busy = false;
                _vm.BusyText = "";
                _vm.ProgressVisible = false;
                _queue.Release();
                Refresh();
            }
        }

        private async Task InstallFromText(string text, bool fromClipboard)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (!NexusLink.TryParse(text, out var link))
            {
                if (!fromClipboard)
                {
                    string path = text.Trim().Trim('"');
                    if (File.Exists(path) || Directory.Exists(path)) await InstallFile(path, null);
                    else Log("Das ist kein Nexus-Link. Erwartet z. B. https://www.nexusmods.com/tcgcardshopsimulator/mods/123");
                }
                return;
            }
            await InstallFromLink(link);
        }

        private async Task InstallFromLink(NexusLink link)
        {
            if (link.Game != Game.NexusDomain)
            {
                if (link.IsNxm && !string.IsNullOrEmpty(_settings.PreviousNxmCommand))
                {
                    try
                    {
                        NxmProtocol.Forward(_settings.PreviousNxmCommand, link.Raw);
                        Log($"Link für ein anderes Spiel ({link.Game}) an den vorherigen Mod-Manager weitergegeben.");
                    }
                    catch (Exception ex)
                    {
                        Log("Weitergeben an den vorherigen Mod-Manager fehlgeschlagen: " + ex.Message);
                    }
                }
                else
                {
                    Log($"Der Link gehört zu einem anderen Spiel ({link.Game}) und wird ignoriert.");
                }
                return;
            }

            if (NexusAccess.Disabled)
            {
                OpenUrl(link.IsCollection ? link.CollectionUrl : link.PageUrl);
                Log("Die Nexus-Seite ist offen. Lade die Datei dort mit \"Manual Download\" herunter und zieh sie hier ins Fenster.");
                return;
            }

            var nexus = new NexusClient(_nexusAuth);
            if (!nexus.SignedIn)
            {
                Log("Für Nexus-Links musst du angemeldet sein. Bitte unter Einstellungen > Nexus Mods anmelden.");
                _vm.SelectedTab = SettingsTab;
                return;
            }

            if (link.IsCollection)
            {
                await LoadCollection(link);
                return;
            }

            await Run("Nexus-Mod wird installiert", async (log, ct) =>
            {
                var result = await InstallNexusFile(nexus, link.Game, link.ModId, link.FileId, link.Key, link.Expires, link.IsNxm, null, log, ct);
                if (result == NexusInstallResult.NeedsWebsite)
                    log.Report("Kostenloses Nexus-Konto: Nexus erlaubt den Download nur über die Website. Die Seite ist offen. " +
                               "Klicke dort bei der Datei auf \"Mod Manager Download\"" +
                               (_vm.WatchDownloads ? " oder \"Manual Download\". Der Manager installiert die Datei danach automatisch." : ". Der Manager installiert danach automatisch."));
            });
        }

        private enum NexusInstallResult { Installed, NeedsWebsite }

        /// <summary>
        /// Laedt eine Datei einer Nexus-Mod und installiert sie. Ohne Premium (und ohne nxm-Schluessel) wird
        /// stattdessen die Dateiseite geoeffnet und auf den Download gewartet (nxm-Link oder Downloads-Ordner).
        /// </summary>
        private async Task<NexusInstallResult> InstallNexusFile(NexusClient nexus, string game, int modId, int? fileId, string key, string expires,
            bool fromNxm, string collectionSlug, IProgress<string> log, CancellationToken ct)
        {
            log.Report("Frage Nexus nach Mod " + modId + " ...");
            var mod = await nexus.GetMod(game, modId, ct);
            var files = await nexus.GetFiles(game, modId, ct);
            var file = fileId.HasValue ? files.FirstOrDefault(f => f.FileId == fileId.Value) : NexusClient.PickMainFile(files);
            if (file == null) throw new InvalidOperationException($"\"{mod.Name}\" hat keine passende Datei zum Herunterladen.");
            _vm.BusyText = $"{mod.Name}: {file.Name} {file.Version}";

            // Gehoert die Datei zu einer laufenden Kollektion, das mit vermerken
            collectionSlug ??= _vm.Collection?.Items.FirstOrDefault(i => i.Entry.FileId == file.FileId)?.Slug;
            string collectionName = collectionSlug != null && _vm.Collection?.Slug == collectionSlug ? _vm.Collection.Name : null;

            var source = new InstallSource
            {
                DisplayName = mod.Name,
                Version = file.Version ?? mod.Version,
                NexusGame = game,
                NexusModId = modId,
                NexusFileId = file.FileId,
                Source = $"https://www.nexusmods.com/{game}/mods/{modId}",
                Collection = collectionSlug,
                CollectionName = collectionName,
                NexusFileName = file.Name,
                NexusFileCategory = file.Category,
            };

            string url;
            try
            {
                url = await nexus.GetDownloadUrl(game, modId, file.FileId, key, expires, ct);
            }
            catch (NexusException ex) when (ex.Status == HttpStatusCode.Forbidden && !fromNxm)
            {
                OpenUrl($"https://www.nexusmods.com/{game}/mods/{modId}?tab=files&file_id={file.FileId}");
                _waitingSources[file.FileId] = (file.FileName, source);
                if (_vm.WatchDownloads) _watcher.Expect(file.FileName, source);
                return NexusInstallResult.NeedsWebsite;
            }

            string target = Path.Combine(Path.GetTempPath(), "ShopLoaderManager", "downloads", file.FileName ?? (file.FileId + ".zip"));
            log.Report($"Lade {file.FileName} ({Math.Max(1, file.SizeKb / 1024)} MB) ...");
            _vm.Progress = 0;
            _vm.ProgressVisible = true;
            await NexusClient.Download(url, target, new Progress<double>(p => _vm.Progress = p), ct);
            _vm.ProgressVisible = false;

            var results = await new ModInstaller(_vm.GamePath).Install(target, source, log, ct);
            try { File.Delete(target); } catch { }
            log.Report($"Fertig: {string.Join(", ", results.Select(r => r.Name))}");
            OnNexusFileInstalled(file.FileId);
            return NexusInstallResult.Installed;
        }

        private async Task InstallFile(string path, InstallSource source)
        {
            await Run("Mod wird installiert", async (log, ct) =>
            {
                var results = await new ModInstaller(_vm.GamePath).Install(path, source ?? new InstallSource { Source = Path.GetFileName(path) }, log, ct);
                log.Report($"Fertig: {string.Join(", ", results.Select(r => r.Name))}");
                if (source?.NexusFileId != null) OnNexusFileInstalled(source.NexusFileId.Value);
            });
        }

        private async Task PickAndInstallFile()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Mod-Datei wählen",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Mods (ZIP, 7z, RAR, DLL)") { Patterns = new[] { "*.zip", "*.7z", "*.rar", "*.dll" } },
                },
            });
            foreach (var f in files)
            {
                string p = f.TryGetLocalPath();
                if (p != null) await InstallFile(p, WaitingSourceFor(p));
            }
        }

        /// <summary>Nexus-Dateien, auf deren Download gerade gewartet wird (Datei-ID -> Herkunft).</summary>
        private readonly Dictionary<int, (string FileName, InstallSource Source)> _waitingSources = new Dictionary<int, (string, InstallSource)>();

        /// <summary>Passt eine von Hand gewählte Datei zu einem erwarteten Nexus-Download? Dann dessen Angaben nehmen,
        /// damit Kollektionen weiterlaufen und die Mod als Nexus-Mod erkannt wird.</summary>
        private InstallSource WaitingSourceFor(string path)
        {
            string name = Path.GetFileName(path);
            foreach (var w in _waitingSources.Values)
                if (DownloadWatcher.MatchesStrict(name, w.FileName, w.Source)) return w.Source;
            return null;
        }

        private async Task OnDrop(DragEventArgs e)
        {
            var files = e.Data.GetFiles();
            if (files != null)
            {
                foreach (var f in files)
                {
                    string p = f.TryGetLocalPath();
                    if (p != null) await InstallFile(p, WaitingSourceFor(p));
                }
                return;
            }
            string text = e.Data.GetText();
            if (!string.IsNullOrEmpty(text)) await InstallFromText(text, false);
        }

        private readonly NexusAuth _nexusAuth;

        private async Task PollClipboard()
        {
            try
            {
                var cb = Clipboard;
                if (cb == null) return;
                string text = await cb.GetTextAsync();
                if (!_clipPrimed)
                {
                    // Was beim Start schon in der Zwischenablage lag, wird nicht installiert
                    _clipPrimed = true;
                    _lastClip = text;
                    return;
                }
                if (text == _lastClip) return;
                _lastClip = text;
                if (!NexusLink.TryParse(text, out var link) || link.Game != Game.NexusDomain) return;
                _vm.LinkText = link.Raw;
                if (!_vm.AutoInstall) return; // Der Link steht bereit, installiert wird erst per Klick
                Log("Nexus-Link aus der Zwischenablage erkannt: " + link.PageUrl);
                await InstallFromLink(link);
            }
            catch
            {
                // Zwischenablage gerade belegt
            }
        }

        private async Task CheckUpdates()
        {
            var nexus = new NexusClient(_nexusAuth);
            var withGitHub = _allMods.Where(m => m.Meta?.GitHubRepo != null).ToList();
            var withNexus = NexusAccess.Enabled ? _allMods.Where(m => m.Meta?.NexusModId != null && m.Meta.GitHubRepo == null).Select(m => new ModItem(m)).ToList() : new List<ModItem>();
            if (withNexus.Count > 0 && !nexus.SignedIn) { Log("Für die Update-Prüfung bei Nexus musst du angemeldet sein (Einstellungen > Nexus Mods)."); withNexus.Clear(); }
            if (withNexus.Count + withGitHub.Count == 0)
            {
                Log(NexusAccess.Enabled ? "Keine Mods, die sich prüfen lassen." : "Keine Mods aus GitHub-Releases installiert. Nexus-Mods lassen sich in dieser Version nicht prüfen.");
                return;
            }
            await Run("Suche Updates", async (log, ct) =>
            {
                int found = 0, failed = 0;
                var updates = new Dictionary<string, string>();
                foreach (var item in withNexus)
                {
                    var meta = item.Mod.Meta;
                    var files = await nexus.GetFiles(meta.NexusGame ?? Game.NexusDomain, meta.NexusModId.Value, ct);
                    var main = NexusClient.PickMainFile(files);
                    if (main != null && main.FileId != meta.NexusFileId && IsNewer(main.Version, meta.Version))
                    {
                        updates[item.Mod.Key] = main.Version ?? "neu";
                        found++;
                    }
                }
                foreach (var mod in withGitHub)
                {
                    try
                    {
                        var rel = await GitHubReleases.GetLatest(mod.Meta.GitHubRepo, ct);
                        if (rel == null || !IsNewer(rel.Tag, mod.Meta.GitHubTag)) continue;
                        updates[mod.Key] = rel.Tag;
                        found++;
                    }
                    catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is InvalidOperationException || ex is OperationCanceledException)
                    {
                        failed++;
                        log.Report($"{mod.Name}: Prüfung fehlgeschlagen: {ex.Message}");
                    }
                }
                _updates.Clear();
                foreach (var kv in updates) _updates[kv.Key] = kv.Value;
                Refresh();
                log.Report(found > 0 ? $"{found} Update(s) gefunden." : failed > 0 ? "Keine Updates gefunden, aber nicht alle Mods ließen sich prüfen." : "Alle geprüften Mods sind aktuell.");
            });
        }

        private static bool IsNewer(string candidate, string current)
        {
            if (string.IsNullOrEmpty(candidate)) return false;
            if (string.IsNullOrEmpty(current)) return true;
            string Clean(string s) => s.Trim().TrimStart('v', 'V');
            if (Version.TryParse(Clean(candidate), out var a) && Version.TryParse(Clean(current), out var b)) return a > b;
            return !string.Equals(Clean(candidate), Clean(current), StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------ Mod-Zeilen

        private ModItem ItemOf(object sender) => (sender as Control)?.DataContext as ModItem;

        private void OnToggleMod(object sender, RoutedEventArgs e)
        {
            var item = ItemOf(sender);
            if (item == null) return;
            try
            {
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                bool on = (sender as ToggleSwitch)?.IsChecked == true;
                new ModLibrary(_vm.GamePath).SetEnabled(item.Mod, on);
                Log($"{item.Name} " + (on ? "eingeschaltet." : "ausgeschaltet."));
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        private static string ModKey(InstalledMod m) => m.Key;

        private void ToggleAllMods()
        {
            try
            {
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                var lib = new ModLibrary(_vm.GamePath);
                var mods = lib.Scan();
                var on = mods.FindAll(m => m.Enabled);
                int changed = 0;
                if (on.Count > 0)
                {
                    _settings.ModsOnBeforeAllOff = on.ConvertAll(ModKey);
                    _settings.Save();
                    foreach (var m in on) { lib.SetEnabled(m, false); changed++; }
                    Log($"Alle Mods ausgeschaltet ({changed}). Das Spiel startet jetzt ohne Mods.");
                }
                else
                {
                    var remembered = _settings.ModsOnBeforeAllOff;
                    var targets = remembered?.Count > 0 ? mods.FindAll(m => remembered.Contains(ModKey(m))) : mods;
                    if (targets.Count == 0) targets = mods;
                    foreach (var m in targets) { lib.SetEnabled(m, true); changed++; }
                    _settings.ModsOnBeforeAllOff = null;
                    _settings.Save();
                    Log($"{changed} Mods wieder eingeschaltet.");
                }
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        private async void OnUpdateMod(object sender, RoutedEventArgs e)
        {
            var item = ItemOf(sender);
            var meta = item?.Mod.Meta;
            if (meta?.GitHubRepo != null) { await InstallFromGitHub(EntryFor(item.Mod), false); return; }
            if (meta?.NexusModId == null) return;
            _updates.Remove(item.Mod.Key);
            await InstallFromLink(NexusLink.ForMod(meta.NexusGame ?? Game.NexusDomain, meta.NexusModId.Value));
        }

        private void OnOpenNexus(object sender, RoutedEventArgs e)
        {
            var url = ItemOf(sender)?.Mod.NexusUrl;
            if (url != null) OpenUrl(url);
        }

        private void OnOpenModFolder(object sender, RoutedEventArgs e)
        {
            var dir = ItemOf(sender)?.Mod.Directory;
            if (dir == null) return;
            OpenPath(File.Exists(dir) ? Path.GetDirectoryName(dir) : dir);
        }

        private void OnRemoveMod(object sender, RoutedEventArgs e)
        {
            var item = ItemOf(sender);
            if (item == null) return;
            try
            {
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                string backup = new ModLibrary(_vm.GamePath).Remove(item.Mod);
                Log($"{item.Name} entfernt (gesichert in {backup}).");
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        // ------------------------------------------------------------------ Einstellungen

        private bool _nexusSigningIn;

        private async Task NexusSignIn()
        {
            if (_nexusSigningIn) return;
            _nexusSigningIn = true;
            NexusSignInButton.IsEnabled = false;
            Log("Nexus: Bitte im Browser anmelden und den Zugriff erlauben ...");
            try
            {
                await _nexusAuth.SignIn(OpenUrl);
                var s = _nexusAuth.Session;
                BringToFront();
                Log($"Nexus: angemeldet als {s?.UserName}" + (s?.IsPremium == true ? " (Premium)." : " (kostenloses Konto)."));
            }
            catch (Exception ex) when (ex is NexusException || ex is System.Net.Http.HttpRequestException || ex is OperationCanceledException || ex is System.Net.Sockets.SocketException)
            {
                Log("Nexus: " + ex.Message);
            }
            finally
            {
                _nexusSigningIn = false;
                NexusSignInButton.IsEnabled = true;
            }
        }

        private void UpdateNexusChip()
        {
            var s = _nexusAuth.Session;
            _vm.NexusSignedIn = s != null;
            if (s != null)
            {
                _vm.NexusStatus = "Nexus: " + s.UserName + (s.IsPremium ? " (Premium)" : "");
                _vm.NexusBrush = Brushes2.Ok;
                _vm.NexusDetail = s.IsPremium
                    ? $"Angemeldet als {s.UserName} mit Premium: Links werden direkt heruntergeladen und installiert."
                    : $"Angemeldet als {s.UserName} (kostenlos). Nexus erlaubt Downloads für kostenlose Konten nur über die Website: " +
                      "Der Manager öffnet die Dateiseite, du klickst auf \"Mod Manager Download\" oder \"Manual Download\", den Rest erledigt der Manager.";
            }
            else
            {
                _vm.NexusStatus = "Nexus: nicht angemeldet";
                _vm.NexusBrush = Brushes2.Off;
                _vm.NexusDetail = "Nicht angemeldet.";
            }
        }

        private void RegisterNxm()
        {
            try
            {
                string previous = NxmProtocol.Register();
                if (previous != null && !NxmProtocol.IsOwnCommand(previous))
                {
                    _settings.PreviousNxmCommand = previous;
                    _settings.Save();
                    Log("nxm-Links öffnen jetzt den Manager. Links für andere Spiele gehen weiter an das bisherige Programm.");
                }
                else
                {
                    Log("nxm-Links öffnen jetzt den Manager.");
                }
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        private void UnregisterNxm()
        {
            try
            {
                NxmProtocol.Unregister(_settings.PreviousNxmCommand);
                Log(string.IsNullOrEmpty(_settings.PreviousNxmCommand) ? "nxm-Verknüpfung entfernt." : "nxm-Links gehen wieder an das vorherige Programm.");
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        private void ToggleBepInEx()
        {
            try
            {
                new LoaderSetup(_vm.GamePath).SetBepInExEnabled(BepToggle.IsChecked == true);
                Log(BepToggle.IsChecked == true ? "BepInEx startet beim nächsten Spielstart mit." : "BepInEx wird beim nächsten Spielstart nicht gestartet.");
            }
            catch (Exception ex)
            {
                Log("Fehler: " + ex.Message);
            }
            Refresh();
        }

        // ------------------------------------------------------------------ Hilfen

        /// <summary>Bringt ShopLoader im Spielordner auf den Stand, den der Manager mitbringt (nur wenn das Spiel nicht läuft).</summary>
        private async Task AutoUpdateLoader()
        {
            try
            {
                if (!Game.IsValidPath(_vm.GamePath) || Game.IsRunning()) return;
                var setup = new LoaderSetup(_vm.GamePath);
                // Nur aktualisieren, nicht ungefragt neu installieren
                if (setup.InstalledVersion == null || !setup.LoaderNeedsUpdate) return;
                await Run("TheosModLoader wird aktualisiert", (log, ct) => setup.InstallShopLoader(log, ct));
            }
            catch (Exception ex)
            {
                Log("TheosModLoader-Update fehlgeschlagen: " + ex.Message);
            }
        }

        /// <summary>Mods aus Manager 0.2.x auf die dateigenaue Ablage umstellen (einmalig, nur wenn das Spiel nicht läuft).</summary>
        private async Task MigrateLegacyMods()
        {
            try
            {
                if (!Game.IsValidPath(_vm.GamePath)) return;
                var lib = new ModLibrary(_vm.GamePath);
                var mig = new LegacyMigration(lib);
                if (!mig.Needed) return;
                if (Game.IsRunning()) { Log("Einige BepInEx-Mods liegen noch im alten Ordner-Schema. Bitte das Spiel beenden und den Manager neu starten, dann werden sie umgestellt."); return; }
                await Run("BepInEx-Mods werden umgestellt", (log, ct) => { mig.Run(log); return Task.CompletedTask; });
            }
            catch (Exception ex)
            {
                Log("Umstellung fehlgeschlagen: " + ex.Message);
            }
        }

        private async void Play()
        {
            if (!Game.IsValidPath(_vm.GamePath)) { Log("Spiel nicht gefunden."); return; }
            await AutoUpdateLoader();
            await MigrateLegacyMods();
            if (!new LoaderSetup(_vm.GamePath).LoaderReady) Log("Hinweis: TheosModLoader ist nicht (richtig) installiert, das Spiel startet ohne Mods.");
            if (!string.IsNullOrEmpty(_appId)) OpenUrl("steam://rungameid/" + _appId);
            else Process.Start(new ProcessStartInfo(Path.Combine(_vm.GamePath, Game.ExeName)) { WorkingDirectory = _vm.GamePath, UseShellExecute = true });
            Log("Spiel wird gestartet.");
        }

        private void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
        }

        private void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log("Konnte nicht öffnen: " + ex.Message); }
        }

        private void OpenPath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) { Log("Nicht vorhanden: " + path); return; }
            OpenUrl(path);
        }
    }
}
