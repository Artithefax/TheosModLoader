using System.Collections.Generic;
using Avalonia.Media;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Eine Zeile im Tab "Katalog".</summary>
    public sealed class CatalogItemVM
    {
        public CatalogItemVM(CatalogEntry entry, InstalledMod installed, string update, List<string> requires)
        {
            Entry = entry;
            _installed = installed;
            _update = update;
            _requires = requires;
        }

        private readonly InstalledMod _installed;
        private readonly string _update;
        private readonly List<string> _requires;

        public CatalogEntry Entry { get; }
        public string Name => Entry.Name;
        public string AuthorText => string.IsNullOrWhiteSpace(Entry.Author) ? "" : "von " + Entry.Author;
        public string Summary => Entry.Summary;
        public string SourceLabel => Entry.IsGitHub ? "GitHub" : "Nexus Mods";
        public IBrush SourceBrush => Entry.IsGitHub ? Brushes2.Accent : Brushes2.Off;
        public bool HasRequires => _requires.Count > 0;
        public string RequiresText => "Braucht außerdem: " + string.Join(", ", _requires);

        public bool IsInstalled => _installed != null;
        public string InstalledText => string.IsNullOrEmpty(_installed?.Version) ? "installiert" : "installiert: v" + _installed.Version.TrimStart('v', 'V');
        public IBrush InstalledBrush => Brushes2.Ok;
        public bool CanInstall => Entry.IsGitHub && (!IsInstalled || _update != null);
        public string InstallText => _update != null ? "Update auf v" + _update.TrimStart('v', 'V') : "Installieren";
        public string PageText => Entry.IsGitHub ? "GitHub-Seite" : "Auf Nexus öffnen";
    }
}
