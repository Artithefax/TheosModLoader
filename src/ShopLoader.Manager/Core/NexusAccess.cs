namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Zugriff auf die Nexus-API. Nexus erlaubt persönliche API-Schlüssel nur zum Testen und für den Eigengebrauch,
    /// öffentliche Programme müssen registriert sein. Deshalb ist der Zugriff in der öffentlichen Fassung aus.
    /// Testfassung: dotnet publish ... -p:NexusTestBuild=true (nicht weitergeben).
    /// </summary>
    public static class NexusAccess
    {
#if NEXUS_PERSONAL_KEY
        public static readonly bool Enabled = true;
#else
        public static readonly bool Enabled = false;
#endif
        public static bool Disabled => !Enabled;

        public static string LinkWatermark => Enabled
            ? "Link einer Nexus-Mod oder -Kollektion hier einfügen"
            : "Nexus-Link oder Pfad einer Mod-Datei hier einfügen";

        public static string LinkTip => Enabled
            ? "Tipp: Kopiere auf Nexus einfach den Link einer Mod oder Kollektion (Strg+C). Der Manager erkennt ihn und installiert automatisch. ZIP, 7z, RAR oder DLL kannst du auch ins Fenster ziehen."
            : "Tipp: Lade Mods auf Nexus mit \"Manual Download\" herunter und zieh die Datei (ZIP, 7z, RAR oder DLL) ins Fenster.";
    }
}
