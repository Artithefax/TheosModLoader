using System;
using System.Linq;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }

        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class ModItem : Observable
    {
        public ModItem(InstalledMod mod) { Mod = mod; _enabled = mod.Enabled; }

        public InstalledMod Mod { get; }
        public string Name => Mod.Name;
        public string VersionText => string.IsNullOrEmpty(Mod.Version) ? "" : "v" + Mod.Version.TrimStart('v', 'V');
        public string Description => string.IsNullOrWhiteSpace(Mod.Description) ? (Mod.Authors != null ? "von " + Mod.Authors : "") : Mod.Description;
        public string SourceText => Mod.Meta?.NexusModId != null ? $"Nexus Mods #{Mod.Meta.NexusModId}" : Mod.Meta?.GitHubRepo != null ? "GitHub: " + Mod.Meta.GitHubRepo : (Mod.Meta != null ? "Aus Datei installiert" : "Von Hand installiert");
        public string KindLabel => Mod.KindLabel;
        public IBrush KindBrush => Mod.Kind == ModKind.ShopLoader ? Brushes2.Accent : Brushes2.Purple;
        public bool HasNexus => Mod.NexusUrl != null;
        public System.Collections.Generic.List<CollectionRef> Collections => Mod.Meta?.AllCollections() ?? new System.Collections.Generic.List<CollectionRef>();
        public bool HasCollections => Collections.Count > 0;
        public string CollectionsText
        {
            get
            {
                var c = Collections;
                if (c.Count == 0) return "";
                return (c.Count == 1 ? "Kollektion: " : "Kollektionen: ") + string.Join(", ", c.ConvertAll(x => x.DisplayName));
            }
        }

        private bool _enabled;
        public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) Raise(nameof(RowOpacity)); } }
        public double RowOpacity => _enabled ? 1.0 : 0.55;

        private string _updateVersion;
        public string UpdateVersion
        {
            get => _updateVersion;
            set { if (Set(ref _updateVersion, value)) { Raise(nameof(HasUpdate)); Raise(nameof(UpdateText)); } }
        }
        public bool HasUpdate => !string.IsNullOrEmpty(_updateVersion);
        public string UpdateText => HasUpdate ? "Update auf v" + _updateVersion.TrimStart('v', 'V') : "";

        // ---- Diagnose
        public ModDiagnosis Diagnosis { get; set; }
        public ModHealth Health => Diagnosis?.Health ?? ModHealth.Unknown;
        public bool HasHealth => Diagnosis != null && Health != ModHealth.Unknown;
        public string HealthText => Diagnosis?.Summary ?? "";
        public IBrush HealthBrush => Health switch
        {
            ModHealth.Ok or ModHealth.Content => Brushes2.Ok,
            ModHealth.Warning => Brushes2.Warn,
            ModHealth.Error or ModHealth.NotLoaded => Brushes2.Bad,
            _ => Brushes2.Off,
        };
        public bool IsProblem => Health is ModHealth.Error or ModHealth.NotLoaded or ModHealth.Warning;
        public string ProblemText
        {
            get
            {
                if (Diagnosis == null || !IsProblem) return "";
                var lines = new System.Collections.Generic.List<string>();
                lines.AddRange(Diagnosis.Details.Take(3).Select(l => Cut(l, 200)));
                lines.AddRange(Diagnosis.Hints.Take(3));
                int more = Diagnosis.Details.Count - 3;
                if (more > 0) lines.Add($"... und {more} weitere Meldungen (Maus auf den roten Status halten für mehr, oder BepInEx-Log öffnen)");
                return string.Join("\n", lines);
            }
        }
        public IBrush ProblemBrush => Health == ModHealth.Warning ? Brushes2.WarnText : Brushes2.BadText;
        public string HealthTip => Health switch
        {
            ModHealth.Ok => "Laut Log beim letzten Spielstart geladen, ohne Fehler.",
            ModHealth.Content => "Inhalts-Paket ohne eigenen Code; keine Fehler im Log gefunden.",
            ModHealth.NotStartedYet => "Seit der Installation wurde das Spiel noch nicht gestartet.",
            ModHealth.Off => "Ausgeschaltet.",
            _ => string.Join("\n", (Diagnosis?.Details ?? new System.Collections.Generic.List<string>()).Take(12).Select(l => Cut(l, 300))
                                     .Concat(Diagnosis?.Hints ?? new System.Collections.Generic.List<string>())),
        };
        private static string Cut(string s, int n) => s.Length <= n ? s : s.Substring(0, n) + " ...";

        // ---- Einstellungen und ältere Version
        public System.Collections.Generic.List<string> ConfigPaths { get; set; } = new System.Collections.Generic.List<string>();
        public bool HasConfig => ConfigPaths.Count > 0;
        public VersionBackups.Snapshot Previous { get; set; }
        public bool CanRollback => Previous != null;
        public string RollbackText => Previous == null ? "" : "Zurück auf " + (string.IsNullOrEmpty(Previous.Version) ? "vorige Version" : "v" + Previous.Version.TrimStart('v', 'V'));
        public string RollbackTip => Previous == null ? "" : "Stellt die gesicherte Version wieder her: " + Previous.Label;
    }

    /// <summary>Ein Speicherplatz des Spiels, wie er jetzt ist.</summary>
    public sealed class LiveSlotVM
    {
        public int Slot { get; init; }
        public SaveInfo Info { get; init; }
        public DateTime? Saved { get; init; }
        public string Title => SaveBackups.SlotName(Slot) + (string.IsNullOrEmpty(Info?.Shop) ? "" : $"  „{Info.Shop}“");
        public string Detail => Saved == null ? "leer" : Info?.Text ?? "Inhalt nicht lesbar";
        public string SavedText => Saved == null ? "" : $"gespeichert {Saved:dd.MM. HH:mm}";
    }

    /// <summary>Ein Spielstand in einer Sicherung, mit Knopf zum Zurückholen.</summary>
    public sealed class SaveSlotVM
    {
        public SaveBackups.Backup Backup { get; init; }
        public int Slot { get; init; }
        public SaveInfo Info { get; init; }
        public string Name => SaveBackups.SlotName(Slot);
        public string Detail => Info?.Text ?? "";
    }

    public sealed class SaveBackupVM
    {
        public SaveBackups.Backup Backup { get; init; }
        public System.Collections.Generic.List<SaveSlotVM> Slots { get; init; }
        private string When => Backup.Time.ToString("dddd, dd.MM.yyyy  HH:mm", new System.Globalization.CultureInfo("de-DE"));
        public string Title => Backup.Note ?? When;
        public string Detail => (Backup.Note == null ? "automatisch" : When) + $"  ·  {Backup.Bytes / 1024.0 / 1024.0:0.0} MB" +
                                (Backup.HasModFiles ? "" : "  ·  ohne die Speicherdateien anderer Mods");
        public string NameButton => Backup.Note == null ? "Benennen" : "Umbenennen";
        public bool HasSeveral => Backup.Slots.Count > 1;
    }

    public static class Brushes2
    {
        public static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#2E7D4F"));
        public static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#9A6A12"));
        public static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#9B2C2C"));
        public static readonly IBrush Off = new SolidColorBrush(Color.Parse("#3A4050"));
        public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#2F6FD6"));
        public static readonly IBrush Purple = new SolidColorBrush(Color.Parse("#7448C2"));
        public static readonly IBrush WarnText = new SolidColorBrush(Color.Parse("#E0B354"));
        public static readonly IBrush BadText = new SolidColorBrush(Color.Parse("#F08080"));
    }

    public sealed class MainViewModel : Observable
    {
        public ObservableCollection<ModItem> Mods { get; } = new ObservableCollection<ModItem>();
        public ObservableCollection<string> Activity { get; } = new ObservableCollection<string>();

        private string _gamePath; public string GamePath { get => _gamePath; set => Set(ref _gamePath, value); }
        private string _gameStatus = "Spiel: suche ..."; public string GameStatus { get => _gameStatus; set => Set(ref _gameStatus, value); }
        private IBrush _gameBrush = Brushes2.Off; public IBrush GameBrush { get => _gameBrush; set => Set(ref _gameBrush, value); }
        private string _loaderStatus = "TheosModLoader: -"; public string LoaderStatus { get => _loaderStatus; set => Set(ref _loaderStatus, value); }
        private IBrush _loaderBrush = Brushes2.Off; public IBrush LoaderBrush { get => _loaderBrush; set => Set(ref _loaderBrush, value); }
        private string _bepStatus = "BepInEx: -"; public string BepStatus { get => _bepStatus; set => Set(ref _bepStatus, value); }
        private IBrush _bepBrush = Brushes2.Off; public IBrush BepBrush { get => _bepBrush; set => Set(ref _bepBrush, value); }
        private string _nexusStatus = "Nexus: kein Schlüssel"; public string NexusStatus { get => _nexusStatus; set => Set(ref _nexusStatus, value); }
        private IBrush _nexusBrush = Brushes2.Off; public IBrush NexusBrush { get => _nexusBrush; set => Set(ref _nexusBrush, value); }

        private string _loaderDetail; public string LoaderDetail { get => _loaderDetail; set => Set(ref _loaderDetail, value); }
        private string _bepDetail; public string BepDetail { get => _bepDetail; set => Set(ref _bepDetail, value); }
        private bool _bepEnabled; public bool BepEnabled { get => _bepEnabled; set => Set(ref _bepEnabled, value); }
        private bool _bepInstalled; public bool BepInstalled { get => _bepInstalled; set => Set(ref _bepInstalled, value); }
        private string _nxmDetail; public string NxmDetail { get => _nxmDetail; set => Set(ref _nxmDetail, value); }
        private string _nexusDetail = "Noch kein API-Schlüssel eingetragen."; public string NexusDetail { get => _nexusDetail; set => Set(ref _nexusDetail, value); }

        private string _linkText; public string LinkText { get => _linkText; set => Set(ref _linkText, value); }
        private string _apiKeyInput; public string ApiKeyInput { get => _apiKeyInput; set => Set(ref _apiKeyInput, value); }
        private bool _autoInstall; public bool AutoInstall { get => _autoInstall; set => Set(ref _autoInstall, value); }
        private bool _watchDownloads; public bool WatchDownloads { get => _watchDownloads; set => Set(ref _watchDownloads, value); }

        private bool _busy; public bool Busy { get => _busy; set { if (Set(ref _busy, value)) Raise(nameof(NotBusy)); } }
        public bool NotBusy => !_busy;
        private double _progress; public double Progress { get => _progress; set => Set(ref _progress, value); }
        private bool _progressVisible; public bool ProgressVisible { get => _progressVisible; set => Set(ref _progressVisible, value); }
        private string _busyText; public string BusyText { get => _busyText; set => Set(ref _busyText, value); }

        private string _modsHeader = "Mods"; public string ModsHeader { get => _modsHeader; set => Set(ref _modsHeader, value); }
        private bool _noMods = true; public bool NoMods { get => _noMods; set { if (Set(ref _noMods, value)) Raise(nameof(HasMods)); } }
        public bool HasMods => !_noMods;
        /// <summary>Filter im Mods-Tab: Eintrag 0 = alle, danach "ohne Kollektion" und je Kollektion einer.</summary>
        public ObservableCollection<string> ModFilters { get; } = new ObservableCollection<string>();
        private int _modFilterIndex; public int ModFilterIndex { get => _modFilterIndex; set => Set(ref _modFilterIndex, value); }
        private bool _hasModFilters; public bool HasModFilters { get => _hasModFilters; set => Set(ref _hasModFilters, value); }
        private string _allToggleText = "Alle ausschalten"; public string AllToggleText { get => _allToggleText; set => Set(ref _allToggleText, value); }
        private string _allToggleTip = ""; public string AllToggleTip { get => _allToggleTip; set => Set(ref _allToggleTip, value); }
        // ---- Katalog
        public ObservableCollection<CatalogItemVM> CatalogItems { get; } = new ObservableCollection<CatalogItemVM>();
        private string _catalogSearch; public string CatalogSearch { get => _catalogSearch; set => Set(ref _catalogSearch, value); }
        private string _catalogNote = "Der Katalog wird geladen, sobald du diesen Tab öffnest."; public string CatalogNote { get => _catalogNote; set => Set(ref _catalogNote, value); }

        private int _selectedTab; public int SelectedTab { get => _selectedTab; set => Set(ref _selectedTab, value); }

        // ---- Suche, Sortierung, Diagnose
        private string _searchText; public string SearchText { get => _searchText; set => Set(ref _searchText, value); }
        private int _sortIndex; public int SortIndex { get => _sortIndex; set => Set(ref _sortIndex, value); }
        private bool _onlyProblems; public bool OnlyProblems { get => _onlyProblems; set => Set(ref _onlyProblems, value); }
        private string _diagSummary; public string DiagSummary { get => _diagSummary; set { if (Set(ref _diagSummary, value)) Raise(nameof(HasDiagSummary)); } }
        public bool HasDiagSummary => !string.IsNullOrEmpty(_diagSummary);
        private IBrush _diagBrush = Brushes2.Off; public IBrush DiagBrush { get => _diagBrush; set => Set(ref _diagBrush, value); }
        private string _listNote; public string ListNote { get => _listNote; set { if (Set(ref _listNote, value)) Raise(nameof(HasListNote)); } }
        public bool HasListNote => !string.IsNullOrEmpty(_listNote);

        // ---- Profile
        public ObservableCollection<string> Profiles { get; } = new ObservableCollection<string>();
        private int _profileIndex = -1; public int ProfileIndex { get => _profileIndex; set => Set(ref _profileIndex, value); }
        private bool _hasActiveProfile; public bool HasActiveProfile { get => _hasActiveProfile; set => Set(ref _hasActiveProfile, value); }

        // ---- Alle aktualisieren
        private int _updateCount; public int UpdateCount { get => _updateCount; set { if (Set(ref _updateCount, value)) { Raise(nameof(HasUpdates)); Raise(nameof(UpdateAllText)); } } }
        public bool HasUpdates => _updateCount > 0;
        public string UpdateAllText => $"Alle aktualisieren ({_updateCount})";

        // ---- Fehlersuche
        private bool _bisectActive; public bool BisectActive { get => _bisectActive; set { if (Set(ref _bisectActive, value)) Raise(nameof(NoBisect)); } }
        public bool NoBisect => !_bisectActive;
        private bool _bisectDone; public bool BisectDone { get => _bisectDone; set { if (Set(ref _bisectDone, value)) Raise(nameof(BisectAsking)); } }
        public bool BisectAsking => !_bisectDone;
        private string _bisectTitle; public string BisectTitle { get => _bisectTitle; set => Set(ref _bisectTitle, value); }
        private string _bisectText; public string BisectText { get => _bisectText; set => Set(ref _bisectText, value); }

        // ---- Spielstände
        public ObservableCollection<SaveBackupVM> Saves { get; } = new ObservableCollection<SaveBackupVM>();
        private string _savesInfo; public string SavesInfo { get => _savesInfo; set => Set(ref _savesInfo, value); }
        public ObservableCollection<LiveSlotVM> LiveSlots { get; } = new ObservableCollection<LiveSlotVM>();
        /// <summary>0 alle Plätze, sonst Platz + 1.</summary>
        private int _saveFilter; public int SaveFilter { get => _saveFilter; set => Set(ref _saveFilter, value); }
        private int _keepIndex; public int KeepIndex { get => _keepIndex; set => Set(ref _keepIndex, value); }
        private string _noSavesText; public string NoSavesText { get => _noSavesText; set => Set(ref _noSavesText, value); }
        private bool _noSaves; public bool NoSaves { get => _noSaves; set => Set(ref _noSaves, value); }

        // ---- Manager-Update
        private string _managerUpdateText = "Noch nicht gesucht."; public string ManagerUpdateText { get => _managerUpdateText; set => Set(ref _managerUpdateText, value); }
        private bool _managerUpdateAvailable; public bool ManagerUpdateAvailable { get => _managerUpdateAvailable; set => Set(ref _managerUpdateAvailable, value); }
        private string _managerUpdateButton = "Update installieren"; public string ManagerUpdateButton { get => _managerUpdateButton; set => Set(ref _managerUpdateButton, value); }
        private string _updateRepo; public string UpdateRepo { get => _updateRepo; set => Set(ref _updateRepo, value); }
        private bool _autoCheckManager; public bool AutoCheckManager { get => _autoCheckManager; set => Set(ref _autoCheckManager, value); }
        public string ManagerVersionText => "Dieser Manager: Version " + SelfUpdater.Current.ToString(3);

        private CollectionVM _collection;
        public CollectionVM Collection { get => _collection; set { if (Set(ref _collection, value)) { Raise(nameof(HasCollection)); Raise(nameof(NoCollection)); } } }
        public bool HasCollection => _collection != null;
        public bool NoCollection => _collection == null;
    }
}

namespace ShopLoader.Manager
{
    public enum CollectionItemState { Pending, Skipped, Working, WaitingForWebsite, Installed, AlreadyInstalled, Failed }

    public sealed class CollectionItemVM : Observable
    {
        public CollectionItemVM(CollectionEntry entry, string slug)
        {
            Entry = entry;
            Slug = slug;
            _include = !entry.Optional;
        }

        public CollectionEntry Entry { get; }
        public string Slug { get; }
        public string Title => Entry.ModName ?? Entry.FileTitle ?? ("Mod " + Entry.ModId);
        public string Detail => (Entry.FileTitle != null && Entry.FileTitle != Entry.ModName ? Entry.FileTitle + "  " : "") +
                                (string.IsNullOrEmpty(Entry.Version) ? "" : "v" + Entry.Version.TrimStart('v', 'V'));
        public bool Optional => Entry.Optional;
        public string OptionalText => Entry.Optional ? "optional" : "";

        private bool _include;
        public bool Include { get => _include; set => Set(ref _include, value); }

        private CollectionItemState _state;
        public CollectionItemState State
        {
            get => _state;
            set { if (Set(ref _state, value)) { Raise(nameof(StateText)); Raise(nameof(StateBrush)); Raise(nameof(CanEdit)); Raise(nameof(IsWaiting)); } }
        }

        private string _downloadNote;
        /// <summary>Fortschritt des Browser-Downloads, solange auf die Datei gewartet wird.</summary>
        public string DownloadNote { get => _downloadNote; set { if (Set(ref _downloadNote, value)) Raise(nameof(StateText)); } }

        private string _error;
        public string Error { get => _error; set { if (Set(ref _error, value)) Raise(nameof(StateText)); } }

        public bool CanEdit => _state == CollectionItemState.Pending || _state == CollectionItemState.Skipped;
        public bool IsWaiting => _state == CollectionItemState.WaitingForWebsite;

        public string StateText => _state switch
        {
            CollectionItemState.Pending => _include ? "bereit" : "wird übersprungen",
            CollectionItemState.Skipped => "übersprungen",
            CollectionItemState.Working => "wird installiert ...",
            CollectionItemState.WaitingForWebsite => _downloadNote ?? "warte auf Klick auf Nexus",
            CollectionItemState.Installed => "installiert",
            CollectionItemState.AlreadyInstalled => "schon installiert",
            CollectionItemState.Failed => "Fehler: " + _error,
            _ => "",
        };

        public Avalonia.Media.IBrush StateBrush => _state switch
        {
            CollectionItemState.Installed or CollectionItemState.AlreadyInstalled => Brushes2.Ok,
            CollectionItemState.Working or CollectionItemState.WaitingForWebsite => Brushes2.Accent,
            CollectionItemState.Failed => Brushes2.Bad,
            _ => Brushes2.Off,
        };

        public void RefreshState() => Raise(nameof(StateText));
    }

    public sealed class CollectionVM : Observable
    {
        public string Name { get; init; }
        public string Summary { get; init; }
        public string Slug { get; init; }
        public string Game { get; init; }
        public int Revision { get; init; }
        public string Url => $"https://www.nexusmods.com/games/{Game}/collections/{Slug}";
        public string Header => $"{Name}  (Version {Revision})";
        public System.Collections.ObjectModel.ObservableCollection<CollectionItemVM> Items { get; } = new System.Collections.ObjectModel.ObservableCollection<CollectionItemVM>();

        private string _progressText; public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
        private bool _running; public bool Running { get => _running; set { if (Set(ref _running, value)) Raise(nameof(NotRunning)); } }
        public bool NotRunning => !_running;
    }
}
