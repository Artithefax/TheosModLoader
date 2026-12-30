using HarmonyLib;
using ShopLoader;
using UnityEngine;

namespace HelloMod
{
    public sealed class HelloMod : Mod
    {
        internal static ILog StaticLog;
        private ConfigEntry<bool> _showOverlay;
        private ConfigEntry<string> _greeting;
        private int _days;
        private string _scene = "-";

        public override void OnLoad()
        {
            StaticLog = Log;

            // Einstellungen: landen in ShopLoader/config/hellomod/config.json und unter F8 > Einstellungen
            _showOverlay = Context.Config.Bind("Overlay anzeigen", true, "Zeigt die Info-Zeile oben links");
            _greeting = Context.Config.Bind("Begruessung", "HelloMod aktiv", "Text am Anfang der Info-Zeile");

            Log.Info("Hallo aus HelloMod! Patches werden angewendet.");
            Context.Harmony.PatchAll(typeof(HelloMod).Assembly);
        }

        public override void OnGameReady() => Log.Info("Spiel ist bereit.");

        public override void OnSceneLoaded(string sceneName)
        {
            _scene = sceneName;
            Log.Info("Neue Szene: " + sceneName);
        }

        public override void OnGameSaved() => Log.Info("Spielstand wurde gespeichert.");

        internal void CountDay() => _days++;

        public override void OnGUI()
        {
            if (!_showOverlay.Value) return;
            GUI.Label(new Rect(10, 10, 600, 24), $"{_greeting.Value} | Szene: {_scene} | Tage seit Start: {_days} | Eigene Karten: {ShopLoaderApi.Cards.Count}");
        }

        internal static HelloMod Instance;

        public HelloMod()
        {
            Instance = this;
        }
    }

    /// <summary>Beispiel fuer einen Harmony-Patch auf eine Spielmethode.</summary>
    [HarmonyPatch(typeof(PriceChangeManager), "OnDayStarted")]
    internal static class DayStartedPatch
    {
        private static void Postfix()
        {
            HelloMod.Instance?.CountDay();
            HelloMod.StaticLog?.Info("Ein neuer Tag im Laden beginnt.");
        }
    }
}
