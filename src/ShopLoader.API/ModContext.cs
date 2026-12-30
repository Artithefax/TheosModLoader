using HarmonyLib;

namespace ShopLoader
{
    /// <summary>Alles, was ein Mod ueber sich selbst und seine Umgebung wissen muss.</summary>
    public sealed class ModContext
    {
        private Harmony _harmony;
        private ModConfig _config;

        public ModContext(ModInfo info, ILog log, string configDirectory)
        {
            Info = info;
            Log = log;
            ConfigDirectory = configDirectory;
        }

        public ModInfo Info { get; }
        public ILog Log { get; }

        /// <summary>Ordner, in dem der Mod liegt (Mods/&lt;id&gt;).</summary>
        public string ModDirectory => Info.Directory;

        /// <summary>Ordner fuer Einstellungen dieses Mods (ShopLoader/config/&lt;id&gt;).</summary>
        public string ConfigDirectory { get; }

        /// <summary>Eigene Harmony-Instanz mit der Mod-ID als Kennung.</summary>
        public Harmony Harmony => _harmony ??= new Harmony(Info.Id);

        /// <summary>Einstellungen dieses Mods (config.json im ConfigDirectory, im Spiel ueber F8 aenderbar).</summary>
        public ModConfig Config => _config ??= new ModConfig(System.IO.Path.Combine(ConfigDirectory, "config.json"), Log);

        /// <summary>
        /// Registriert eine eigene Karte. Nur in OnLoad aufrufen, danach ist es zu spaet.
        /// Bildpfade sind relativ zum Mod-Ordner.
        /// </summary>
        public Content.CardDefinition RegisterCard(Content.CardDefinition card)
        {
            if (ShopLoaderApi.CardRegistry == null) throw new System.InvalidOperationException("Karten-Registry nicht verfuegbar");
            if (card.BaseDirectory == null) card.BaseDirectory = ModDirectory;
            return ShopLoaderApi.CardRegistry.Register(Info.Id, card);
        }

        internal bool HasConfig => _config != null && _config.Entries.Count > 0;
    }
}
