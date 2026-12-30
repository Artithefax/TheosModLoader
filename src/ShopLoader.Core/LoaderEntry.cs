using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ShopLoader.Core
{
    /// <summary>
    /// Wird von ShopLoader.Bootstrap aufgerufen, sehr frueh im Spielstart.
    /// Hier noch keine UnityEngine-Typen anfassen, nur Vorbereitung.
    /// </summary>
    public static class LoaderEntry
    {
        private static bool _hooked;

        public static void Start(string gameDir)
        {
            Paths.Init(gameDir);
            Logger.Init(Paths.LogFile);

            var log = Logger.For("ShopLoader");
            log.Info($"TheosModLoader {ShopLoaderApi.LoaderVersion} startet");
            log.Info($"Spielordner: {Paths.GameDir}");
            log.Info($"Mono/CLR: {Environment.Version}");

            // Warten, bis UnityEngine.CoreModule geladen ist, dann auf die erste Szene lauschen.
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            if (AppDomain.CurrentDomain.GetAssemblies().Any(IsCoreModule))
            {
                HookUnity();
            }
        }

        private static bool IsCoreModule(Assembly a) => a.GetName().Name == "UnityEngine.CoreModule";

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
        {
            if (IsCoreModule(args.LoadedAssembly))
            {
                HookUnity();
            }
        }

        private static void HookUnity()
        {
            if (_hooked) return;
            _hooked = true;
            AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            try
            {
                UnityHooks.Install();
            }
            catch (Exception ex)
            {
                Logger.For("ShopLoader").Error("Konnte nicht an Unity andocken", ex);
            }
        }
    }

    internal static class Paths
    {
        public static string GameDir { get; private set; }
        public static string LoaderDir { get; private set; }
        public static string ModsDir { get; private set; }
        public static string ConfigDir { get; private set; }
        public static string LogFile { get; private set; }

        public static void Init(string gameDir)
        {
            GameDir = gameDir;
            LoaderDir = Path.Combine(gameDir, "ShopLoader");
            ModsDir = Path.Combine(gameDir, "Mods");
            ConfigDir = Path.Combine(LoaderDir, "config");
            string logDir = Path.Combine(LoaderDir, "logs");
            Directory.CreateDirectory(ModsDir);
            Directory.CreateDirectory(ConfigDir);
            Directory.CreateDirectory(logDir);
            LogFile = Path.Combine(logDir, "latest.log");
        }
    }
}
