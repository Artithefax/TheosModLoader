namespace ShopLoader
{
    /// <summary>
    /// Basisklasse fuer jeden Mod. Der Loader erstellt genau eine Instanz der Klasse,
    /// die in mod.json unter "entryPoint" steht, und ruft die Methoden unten auf.
    /// Alle Methoden sind optional.
    /// </summary>
    public abstract class Mod
    {
        /// <summary>Zugriff auf Log, Harmony, Ordner und Metadaten dieses Mods.</summary>
        public ModContext Context { get; internal set; }

        /// <summary>Kurz fuer Context.Log.</summary>
        protected ILog Log => Context.Log;

        /// <summary>Direkt nach dem Laden der DLL, bevor die erste Szene geladen ist. Ideal fuer Harmony-Patches.</summary>
        public virtual void OnLoad() { }

        /// <summary>Wenn die erste Szene geladen ist und Unity bereit ist (GameObjects anlegen erlaubt).</summary>
        public virtual void OnGameReady() { }

        /// <summary>Nach jedem Szenenwechsel.</summary>
        public virtual void OnSceneLoaded(string sceneName) { }

        /// <summary>Einmal pro Frame.</summary>
        public virtual void OnUpdate() { }

        /// <summary>Fuer eigene IMGUI-Oberflaechen.</summary>
        public virtual void OnGUI() { }

        /// <summary>Nachdem das Spiel den Spielstand gespeichert hat.</summary>
        public virtual void OnGameSaved() { }

        /// <summary>Beim Beenden des Spiels.</summary>
        public virtual void OnQuit() { }
    }
}
