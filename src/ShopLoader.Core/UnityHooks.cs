using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ShopLoader.Core
{
    /// <summary>Andocken an Unity: erste Szene abwarten, dann Mods laden und den Taktgeber starten.</summary>
    internal static class UnityHooks
    {
        private static readonly ILog Log = Logger.For("ShopLoader");
        private static bool _ready;

        public static void Install()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            Log.Info("Warte auf die erste Szene");
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!_ready)
            {
                _ready = true;
                try
                {
                    OnUnityReady();
                }
                catch (Exception ex)
                {
                    Log.Error("Start der Mods fehlgeschlagen", ex);
                }
            }

            Log.Info($"Szene geladen: {scene.name} ({mode})");
            ModManager.Broadcast("OnSceneLoaded", m => m.OnSceneLoaded(scene.name));
        }

        // Eigene Methode, damit ein Spiel-Update, das Typen aendert, nur die Karten abschaltet.
        private static void InstallCardHooks(Harmony harmony)
        {
            try
            {
                Content.CardInjector.Install(harmony);
            }
            catch (Exception ex)
            {
                Log.Error("Karten-Hooks fehlgeschlagen, eigene Karten sind deaktiviert", ex);
                return;
            }
            try
            {
                Content.SaveGuard.Install(harmony);
            }
            catch (Exception ex)
            {
                Log.Error("Spielstand-Schutz fehlgeschlagen. Mod-Karten landen direkt im Spielstand.", ex);
            }
        }

        private static void OnUnityReady()
        {
            Logger.ForwardToUnity = true;
            Log.Info($"Unity {Application.unityVersion}, Spiel {Application.version}");

            SaveBackup.Run();
            var harmony = new Harmony("shoploader.core");
            GameHooks.Install(harmony);
            Content.CardRegistry.Instance.Init(Paths.ConfigDir);
            InstallCardHooks(harmony);
            ModManager.DiscoverAndLoad();

            var go = new GameObject("ShopLoader");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<LoaderBehaviour>();

            ModManager.Broadcast("OnGameReady", m => m.OnGameReady());
        }
    }

    /// <summary>Spielspezifische Hooks, die als Ereignisse an die Mods gehen.</summary>
    internal static class GameHooks
    {
        private static readonly ILog Log = Logger.For("GameHooks");

        public static void Install(Harmony harmony)
        {
            TryPostfix(harmony, "CGameManager", "SaveGameData", nameof(AfterSave));
        }

        private static void TryPostfix(Harmony harmony, string typeName, string methodName, string postfix)
        {
            try
            {
                Type type = AccessTools.TypeByName(typeName);
                var original = type == null ? null : AccessTools.Method(type, methodName);
                if (original == null)
                {
                    Log.Warn($"{typeName}.{methodName} nicht gefunden, Ereignis deaktiviert (Spiel-Update?)");
                    return;
                }
                harmony.Patch(original, postfix: new HarmonyMethod(typeof(GameHooks), postfix));
                Log.Info($"Hook aktiv: {typeName}.{methodName}");
            }
            catch (Exception ex)
            {
                Log.Error($"Hook {typeName}.{methodName} fehlgeschlagen", ex);
            }
        }

        private static void AfterSave()
        {
            ModManager.Broadcast("OnGameSaved", m => m.OnGameSaved());
        }
    }
}
