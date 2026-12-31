namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Zugriff auf die Nexus-API. Öffentliche Programme müssen bei Nexus registriert sein, die Anmeldung läuft über
    /// OAuth 2 mit PKCE (<see cref="NexusAuth"/>). Bis Nexus die Kennung freischaltet, ist der Zugriff in der
    /// öffentlichen Fassung aus. Danach: ClientId eintragen und Enabled auf true setzen.
    /// Testfassung für die Prüfung durch Nexus: dotnet publish ... -p:NexusTestBuild=true.
    /// </summary>
    public static class NexusAccess
    {
        /// <summary>Öffentliche Kennung, kein Geheimnis. Vorschlag an Nexus, noch nicht freigeschaltet.</summary>
        public const string ClientId = "theosmodloader";

#if NEXUS_TEST_BUILD
        public static readonly bool TestBuild = true;
#else
        public static readonly bool TestBuild = false;
#endif
        public static readonly bool Enabled = TestBuild;
        public static bool Disabled => !Enabled;

        public static string LinkWatermark => Enabled
            ? "Link einer Nexus-Mod oder -Kollektion hier einfügen"
            : "Nexus-Link oder Pfad einer Mod-Datei hier einfügen";

        public static string LinkTip => Enabled
            ? "Tipp: Kopiere auf Nexus den Link einer Mod oder Kollektion (Strg+C). Füge ihn hier ein und klick auf Installieren. ZIP, 7z, RAR oder DLL kannst du auch ins Fenster ziehen."
            : "Tipp: Lade Mods auf Nexus mit \"Manual Download\" herunter und zieh die Datei (ZIP, 7z, RAR oder DLL) ins Fenster.";
    }
}
