using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Tab "Katalog": Mod-Liste aus dem GitHub-Repo, Installation aus GitHub-Releases, Nexus-Mods nur als Link.</summary>
    public partial class MainWindow
    {
        private const int CatalogTab = 1;
        private Catalog _catalog;
        private bool _catalogLoading;

        private async Task LoadCatalog()
        {
            if (_catalogLoading) return;
            _catalogLoading = true;
            _vm.CatalogNote = "Katalog wird geladen ...";
            try
            {
                _catalog = await Catalog.Load(CancellationToken.None);
                if (_catalog.Problems.Count > 0) Log($"Katalog: {_catalog.Problems.Count} fehlerhafte Angabe(n), zuerst: {_catalog.Problems[0]}");
                ShowCatalog();
            }
            catch (Exception ex)
            {
                _vm.CatalogNote = "Der Katalog konnte nicht geladen werden: " + ex.Message;
            }
            finally
            {
                _catalogLoading = false;
            }
        }

        private void ShowCatalog()
        {
            if (_catalog == null) return;
            string q = _vm.CatalogSearch?.Trim();
            bool Has(string s) => s != null && s.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;
            _vm.CatalogItems.Clear();
            foreach (var e in _catalog.Mods)
            {
                if (!string.IsNullOrEmpty(q) && !Has(e.Name) && !Has(e.Author) && !Has(e.Summary)) continue;
                var mod = Catalog.FindInstalled(e, _allMods);
                _vm.CatalogItems.Add(new CatalogItemVM(e, mod, mod == null ? null : _updates.GetValueOrDefault(mod.Key), MissingRequirements(e)));
            }
            _vm.CatalogNote = (_catalog.OfflineReason != null ? $"Der Katalog ließ sich nicht von GitHub laden, das ist die zuletzt gespeicherte Liste. ({_catalog.OfflineReason})\n" : "") +
                              "Mods mit GitHub-Release installiert der Manager direkt. Bei Nexus-Mods öffnet er die Seite: Datei dort mit \"Manual Download\" laden und ins Fenster ziehen. " +
                              "Die Mods stammen von ihren Autoren und sind nicht von TheosModLoader geprüft.";
        }

        private List<string> MissingRequirements(CatalogEntry e) =>
            (e.Requires ?? new List<string>())
                .Select(id => _catalog?.Mods.Find(m => m.Id == id))
                .Where(r => r != null && Catalog.FindInstalled(r, _allMods) == null)
                .Select(r => r.Name).ToList();

        /// <summary>Katalog-Eintrag einer installierten GitHub-Mod. Fehlt sie im Katalog, reichen Name und Repo.</summary>
        private CatalogEntry EntryFor(InstalledMod mod) =>
            _catalog?.Mods.Find(e => string.Equals(e.GitHub, mod.Meta.GitHubRepo, StringComparison.OrdinalIgnoreCase))
            ?? new CatalogEntry { Name = mod.Name, GitHub = mod.Meta.GitHubRepo };

        private async void OnCatalogInstall(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is CatalogItemVM item) await InstallFromGitHub(item.Entry, true);
        }

        private void OnCatalogPage(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is CatalogItemVM item) OpenUrl(item.Entry.PageUrl);
        }

        private async Task InstallFromGitHub(CatalogEntry entry, bool confirm)
        {
            if (confirm)
            {
                var missing = MissingRequirements(entry);
                if (!await Dialogs.Confirm(this, "Mod installieren",
                        $"\"{entry.Name}\"" + (string.IsNullOrWhiteSpace(entry.Author) ? "" : $" von {entry.Author}") + " installieren?\n\n" +
                        $"Quelle: github.com/{entry.GitHub}, neuester Release.\n\n" +
                        (missing.Count > 0 ? $"Die Mod braucht außerdem: {string.Join(", ", missing)}.\n\n" : "") +
                        "Mods sind Programme anderer Leute und laufen mit deinen Rechten. TheosModLoader prüft sie nicht.", "Installieren")) return;
            }
            await Run($"{entry.Name} wird installiert", async (log, ct) =>
            {
                if (Game.IsRunning()) throw new InvalidOperationException("Bitte zuerst das Spiel beenden.");
                var rel = await GitHubReleases.GetLatest(entry.GitHub, ct);
                var asset = rel == null ? null : GitHubReleases.Pick(rel, entry.Asset);
                if (asset == null)
                {
                    OpenUrl($"https://github.com/{entry.GitHub}/releases");
                    log.Report($"{entry.Name}: " + (rel == null ? "Auf GitHub gibt es noch keinen Release." : "Im neuesten Release ist nicht eindeutig, welche Datei die Mod ist.") +
                               " Die Seite ist offen, du kannst die Datei dort laden und ins Fenster ziehen.");
                    return;
                }
                log.Report($"Lade {asset.Name} ({rel.Tag}, {asset.Size / 1024.0 / 1024.0:0.0} MB) ...");
                _vm.Progress = 0;
                _vm.ProgressVisible = true;
                string file = await GitHubReleases.Download(asset, new Progress<double>(p => _vm.Progress = p), ct);
                try
                {
                    _vm.ProgressVisible = false;
                    var source = new InstallSource
                    {
                        DisplayName = entry.Name,
                        Version = rel.Tag,
                        Source = "https://github.com/" + entry.GitHub,
                        GitHubRepo = entry.GitHub,
                        GitHubTag = rel.Tag,
                    };
                    var results = await new ModInstaller(_vm.GamePath).Install(file, source, log, ct);
                    foreach (var m in _allMods.Where(m => string.Equals(m.Meta?.GitHubRepo, entry.GitHub, StringComparison.OrdinalIgnoreCase))) _updates.Remove(m.Key);
                    log.Report($"Fertig: {string.Join(", ", results.Select(r => r.Name))}");
                }
                finally
                {
                    LoaderSetup.TryDelete(Path.GetDirectoryName(file));
                }
            });
        }
    }
}
