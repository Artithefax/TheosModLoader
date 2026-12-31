using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShopLoader.Manager.Core
{
    public sealed class ModProfile
    {
        public string Name { get; set; }
        /// <summary>Mods, die in diesem Profil an sind.</summary>
        public System.Collections.Generic.List<string> On { get; set; } = new System.Collections.Generic.List<string>();
        /// <summary>Alle Mods, die es beim letzten Speichern gab. Neuere Mods bleiben beim Wechseln, wie sie sind.</summary>
        public System.Collections.Generic.List<string> Known { get; set; } = new System.Collections.Generic.List<string>();
    }

    /// <summary>Einstellungen des Managers in %APPDATA%\ShopLoaderManager\settings.json.</summary>
    public sealed class Settings
    {
        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShopLoaderManager");
        private static string FilePath => Path.Combine(Dir, "settings.json");

        public string GamePath { get; set; }

        /// <summary>Anmeldung bei Nexus, unter Windows mit DPAPI an das Benutzerkonto gebunden verschlüsselt.</summary>
        public string NexusSessionProtected { get; set; }

        /// <summary>Persönlicher API-Schlüssel aus alten Testfassungen. Wird nicht mehr benutzt und beim Anmelden gelöscht.</summary>
        public string NexusKeyProtected { get; set; }

        /// <summary>Kopierte Nexus-Links ohne weiteren Klick installieren. Nur wenn der Nutzer das selbst einschaltet.</summary>
        public bool InstallCopiedLinks { get; set; }
        public bool WatchDownloads { get; set; } = true;

        /// <summary>Wie viele Nexus-Seiten (und damit Browser-Downloads) eine Kollektion gleichzeitig öffnet.</summary>
        public int ParallelDownloads { get; set; } = 3;

        /// <summary>nxm-Handler, der vor dem Manager eingetragen war (z. B. Vortex). Fremde Spiele gehen dorthin.</summary>
        public string PreviousNxmCommand { get; set; }

        /// <summary>Mods, die vor "Alle ausschalten" an waren (Art:Ordnername). "Alle einschalten" stellt genau diese wieder her.</summary>
        public System.Collections.Generic.List<string> ModsOnBeforeAllOff { get; set; }

        /// <summary>Gespeicherte Mod-Zusammenstellungen. Die aktive folgt jedem Ein-/Ausschalten.</summary>
        public System.Collections.Generic.List<ModProfile> Profiles { get; set; } = new System.Collections.Generic.List<ModProfile>();
        public string ActiveProfile { get; set; }

        /// <summary>Laufende Fehlersuche (null = keine).</summary>
        public BisectState Bisect { get; set; }

        /// <summary>Anzeige im Mods-Tab: 0 Name, 1 Neueste, 2 Art, 3 Status.</summary>
        public int SortMode { get; set; }

        /// <summary>GitHub-Repo, aus dem der Manager sich selbst aktualisiert.</summary>
        public string UpdateRepo { get; set; } = SelfUpdater.DefaultRepo;
        public bool AutoCheckManagerUpdates { get; set; } = true;
        public DateTime? LastManagerUpdateCheck { get; set; }

        public NexusSession LoadNexusSession()
        {
            string json = Unprotect(NexusSessionProtected);
            if (json == null) return null;
            try { return JsonSerializer.Deserialize<NexusSession>(json); }
            catch (JsonException) { return null; }
        }

        public void SaveNexusSession(NexusSession session)
        {
            NexusSessionProtected = session == null ? null : Protect(JsonSerializer.Serialize(session));
            if (session != null) NexusKeyProtected = null;
        }

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                    if (s.UpdateRepo == SelfUpdater.OldDefaultRepo) s.UpdateRepo = SelfUpdater.DefaultRepo;
                    return s;
                }
            }
            catch
            {
                // kaputte Datei: mit Standardwerten weiter
            }
            return new Settings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }

        private static string Protect(string plain)
        {
            byte[] data = Encoding.UTF8.GetBytes(plain);
            if (OperatingSystem.IsWindows())
                return "dpapi:" + Convert.ToBase64String(Dpapi.Protect(data));
            return "plain:" + Convert.ToBase64String(data);
        }

        private static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return null;
            try
            {
                if (stored.StartsWith("dpapi:") && OperatingSystem.IsWindows())
                    return Encoding.UTF8.GetString(Dpapi.Unprotect(Convert.FromBase64String(stored.Substring(6))));
                if (stored.StartsWith("plain:"))
                    return Encoding.UTF8.GetString(Convert.FromBase64String(stored.Substring(6)));
            }
            catch (CryptographicException)
            {
            }
            return null;
        }
    }
}
