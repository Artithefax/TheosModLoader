using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Nexus-Kollektionen: Liste laden, dann die Mods nacheinander installieren.</summary>
    public partial class MainWindow
    {
        private const int CollectionTab = 2;
        /// <summary>Wie viele Mods gleichzeitig auf einen Download über die Nexus-Seite warten dürfen.</summary>
        private int ParallelDownloads => Math.Clamp(_settings.ParallelDownloads, 1, 6);
        private int WaitingCount => _vm.Collection?.Items.Count(i => i.State == CollectionItemState.WaitingForWebsite) ?? 0;

        private async Task LoadCollection(NexusLink link)
        {
            await Run("Kollektion wird geladen", async (log, ct) =>
            {
                log.Report($"Lade Kollektion {link.CollectionSlug} ...");
                var info = await NexusCollections.Get(_settings.NexusApiKey, link.Game, link.CollectionSlug, link.CollectionRevision, ct);
                var lib = new ModLibrary(_vm.GamePath);
                var installed = lib.Scan();
                int tagged = 0;

                var vm = new CollectionVM { Name = info.Name ?? info.Slug, Summary = info.Summary, Slug = info.Slug, Game = info.Game, Revision = info.Revision };
                foreach (var entry in info.Mods.OrderBy(m => m.Optional).ThenBy(m => m.ModName, StringComparer.CurrentCultureIgnoreCase))
                {
                    var item = new CollectionItemVM(entry, info.Slug);
                    var have = installed.FirstOrDefault(m => m.Meta?.AllFiles().Exists(f => f.FileId == entry.FileId) == true)
                               ?? installed.FirstOrDefault(m => m.Meta?.NexusModId == entry.ModId);
                    if (have != null)
                    {
                        // Schon installierte Mods bekommen die Kollektion ebenfalls vermerkt
                        try { if (lib.TagCollection(have, info.Slug, info.Name, info.Game)) tagged++; } catch { }
                    }
                    if (installed.Any(m => m.Meta?.AllFiles().Exists(f => f.FileId == entry.FileId) == true))
                    {
                        item.Include = false;
                        item.State = CollectionItemState.AlreadyInstalled;
                    }
                    vm.Items.Add(item);
                }
                if (tagged > 0) log.Report($"{tagged} schon installierte Mods als Teil von \"{vm.Name}\" markiert.");
                _vm.Collection = vm;
                UpdateCollectionProgress();
                _vm.SelectedTab = CollectionTab;
                int optional = info.Mods.Count(m => m.Optional);
                log.Report($"Kollektion \"{vm.Name}\": {info.Mods.Count} Mods" + (optional > 0 ? $", davon {optional} optional" : "") +
                           ". Wähle bei Bedarf optionale Mods an und klicke auf \"Kollektion installieren\".");
            });
        }

        private void UpdateCollectionProgress()
        {
            var c = _vm.Collection;
            if (c == null) return;
            int wanted = c.Items.Count(i => i.Include || i.State is CollectionItemState.Installed or CollectionItemState.AlreadyInstalled);
            int done = c.Items.Count(i => i.State is CollectionItemState.Installed or CollectionItemState.AlreadyInstalled);
            c.ProgressText = $"{done} von {wanted} Mods installiert";
            foreach (var i in c.Items) i.RefreshState();
            SaveCollection();
        }

        /// <summary>Offene Kollektion merken, damit sie nach einem Neustart weiterläuft.</summary>
        private void SaveCollection()
        {
            var c = _vm.Collection;
            if (c == null) return;
            var saved = new CollectionStore.SavedCollection
            {
                Name = c.Name, Summary = c.Summary, Slug = c.Slug, Game = c.Game, Revision = c.Revision, SavedAt = DateTime.Now,
            };
            foreach (var i in c.Items)
                saved.Items.Add(new CollectionStore.SavedItem { Entry = i.Entry, Include = i.Include, State = i.State.ToString(), Error = i.Error });
            CollectionStore.Save(saved);
        }

        /// <summary>Beim Start die zuletzt offene Kollektion wiederherstellen. Laufende Downloads werden wieder "bereit";
        /// fertige Dateien im Downloads-Ordner findet der Manager beim Fortsetzen von selbst.</summary>
        private void RestoreCollection()
        {
            var saved = CollectionStore.Load();
            if (saved?.Slug == null || saved.Items == null || saved.Items.Count == 0) return;
            var installed = Game.IsValidPath(_vm.GamePath) ? new ModLibrary(_vm.GamePath).Scan() : new System.Collections.Generic.List<InstalledMod>();
            var vm = new CollectionVM { Name = saved.Name ?? saved.Slug, Summary = saved.Summary, Slug = saved.Slug, Game = saved.Game ?? Game.NexusDomain, Revision = saved.Revision };
            foreach (var si in saved.Items)
            {
                if (si.Entry == null) continue;
                var item = new CollectionItemVM(si.Entry, saved.Slug) { Include = si.Include };
                Enum.TryParse(si.State, out CollectionItemState st);
                if (st is CollectionItemState.Working or CollectionItemState.WaitingForWebsite) st = CollectionItemState.Pending;
                bool isInstalled = installed.Any(m => m.Meta?.AllFiles().Exists(f => f.FileId == si.Entry.FileId) == true);
                if (isInstalled && st is not CollectionItemState.Installed) st = CollectionItemState.AlreadyInstalled;
                if (!isInstalled && st is CollectionItemState.Installed or CollectionItemState.AlreadyInstalled) st = CollectionItemState.Pending; // inzwischen entfernt
                item.State = st;
                item.Error = si.Error;
                vm.Items.Add(item);
            }
            _vm.Collection = vm;
            UpdateCollectionProgress();
            _vm.SelectedTab = CollectionTab;
            int open = vm.Items.Count(i => i.Include && i.State == CollectionItemState.Pending);
            Log($"Kollektion \"{vm.Name}\" wiederhergestellt" + (open > 0 ? $", {open} Mods offen. Klicke auf \"Kollektion installieren\", um weiterzumachen." : "."));
        }

        private async void OnInstallCollection(object sender, RoutedEventArgs e) => await ContinueCollection();

        private void OnCloseCollection(object sender, RoutedEventArgs e)
        {
            _vm.Collection = null;
            CollectionStore.Clear();
            _vm.SelectedTab = 0;
        }

        private void OnOpenCollectionPage(object sender, RoutedEventArgs e)
        {
            if (_vm.Collection != null) OpenUrl(_vm.Collection.Url);
        }

        private void OnParallelChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox cb || cb.SelectedIndex < 0) return;
            int n = cb.SelectedIndex + 1;
            if (n == _settings.ParallelDownloads) return;
            _settings.ParallelDownloads = n;
            _settings.Save();
            Log($"Gleichzeitige Downloads: {n}");
            if (_vm.Collection != null && WaitingCount > 0) Avalonia.Threading.Dispatcher.UIThread.Post(async () => await ContinueCollection());
        }

        private void OnCollectionIncludeChanged(object sender, RoutedEventArgs e) => UpdateCollectionProgress();

        private void OnReopenWaiting(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is CollectionItemVM item)
                OpenUrl($"https://www.nexusmods.com/{_vm.Collection?.Game ?? Game.NexusDomain}/mods/{item.Entry.ModId}?tab=files&file_id={item.Entry.FileId}");
        }

        /// <summary>Heruntergeladene Datei von Hand auswählen, falls der Manager sie nicht von selbst findet.</summary>
        private async void OnPickWaiting(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not CollectionItemVM item) return;
            IStorageFolder start = null;
            try { start = await StorageProvider.TryGetFolderFromPathAsync(DownloadWatcher.DownloadsDir); } catch { }
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Heruntergeladene Datei für \"{item.Title}\" wählen",
                AllowMultiple = false,
                SuggestedStartLocation = start,
                FileTypeFilter = new[] { new FilePickerFileType("Mods (ZIP, 7z, RAR, DLL)") { Patterns = new[] { "*.zip", "*.7z", "*.rar", "*.dll" } } },
            });
            string p = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (p == null) return;
            var source = _waitingSources.TryGetValue(item.Entry.FileId, out var w) ? w.Source : null;
            _watcher.Forget(item.Entry.FileId);
            await InstallFile(p, source ?? new InstallSource
            {
                DisplayName = item.Entry.ModName,
                Version = item.Entry.Version,
                NexusGame = _vm.Collection?.Game ?? Game.NexusDomain,
                NexusModId = item.Entry.ModId,
                NexusFileId = item.Entry.FileId,
                NexusFileName = item.Entry.FileTitle,
                Source = $"https://www.nexusmods.com/{_vm.Collection?.Game ?? Game.NexusDomain}/mods/{item.Entry.ModId}",
                Collection = _vm.Collection?.Slug,
                CollectionName = _vm.Collection?.Name,
            });
        }

        private async void OnSkipWaiting(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not CollectionItemVM item) return;
            item.State = CollectionItemState.Skipped;
            _watcher.Forget(item.Entry.FileId);
            UpdateCollectionProgress();
            await ContinueCollection();
        }

        /// <summary>Installiert die naechsten ausgewaehlten Mods. Haelt an, wenn eine Mod einen Klick auf Nexus braucht.</summary>
        private async Task ContinueCollection()
        {
            var c = _vm.Collection;
            if (c == null || c.Running) return;
            var nexus = new NexusClient(_settings.NexusApiKey);
            c.Running = true;
            try
            {
                while (true)
                {
                    // Genug Nexus-Seiten offen? Dann warten, bis ein Download fertig ist.
                    if (WaitingCount >= ParallelDownloads) break;
                    var next = c.Items.FirstOrDefault(i => i.Include && i.State == CollectionItemState.Pending);
                    if (next == null)
                    {
                        if (WaitingCount == 0 && c.Items.All(i => !i.Include || i.State is CollectionItemState.Installed or CollectionItemState.AlreadyInstalled))
                            Log($"Kollektion \"{c.Name}\" ist vollständig installiert.");
                        break;
                    }

                    next.State = CollectionItemState.Working;
                    NexusInstallResult result = NexusInstallResult.Installed;
                    Exception error = null;
                    await Run($"Kollektion: {next.Title}", async (log, ct) =>
                    {
                        try
                        {
                            result = await InstallNexusFile(nexus, c.Game, next.Entry.ModId, next.Entry.FileId, null, null, false, c.Slug, log, ct);
                        }
                        catch (Exception ex)
                        {
                            error = ex;
                            throw;
                        }
                    });

                    if (error != null)
                    {
                        next.Error = error.Message;
                        next.State = CollectionItemState.Failed;
                    }
                    else if (result == NexusInstallResult.NeedsWebsite)
                    {
                        next.State = CollectionItemState.WaitingForWebsite;
                        Log($"\"{next.Title}\": Klicke auf der geöffneten Nexus-Seite auf \"Mod Manager Download\" oder \"Manual Download\"." +
                            (ParallelDownloads > 1 ? $" Bis zu {ParallelDownloads} Downloads laufen gleichzeitig." : " Danach geht es automatisch mit der nächsten Mod weiter."));
                        // weiter mit der nächsten Mod, solange noch Platz für parallele Downloads ist
                    }
                    else if (next.State != CollectionItemState.Installed)
                    {
                        next.State = CollectionItemState.Installed;
                    }
                    UpdateCollectionProgress();
                }
            }
            finally
            {
                c.Running = false;
                UpdateCollectionProgress();
            }
        }

        /// <summary>Wird nach jeder Nexus-Installation aufgerufen. Gehoert die Datei zur Kollektion, geht es dort weiter.</summary>
        private void OnNexusFileInstalled(int fileId)
        {
            _waitingSources.Remove(fileId);
            _watcher.Forget(fileId);
            var c = _vm.Collection;
            var item = c?.Items.FirstOrDefault(i => i.Entry.FileId == fileId);
            if (item == null) return;
            bool wasWaiting = item.State == CollectionItemState.WaitingForWebsite;
            item.State = CollectionItemState.Installed;
            item.DownloadNote = null;
            UpdateCollectionProgress();
            // Ein Download-Platz ist frei geworden: nächste Mod anstoßen (nach dem laufenden Ablauf)
            if (wasWaiting) Avalonia.Threading.Dispatcher.UIThread.Post(async () => await ContinueCollection());
        }
    }
}
