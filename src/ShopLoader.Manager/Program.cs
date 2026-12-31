using System;
using System.IO;
using Avalonia;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run(args);
            if (args.Length > 0 && args[0] == "--test-auth") return AuthTest.Run();
            if (args.Length > 0 && args[0] == "--test-saves") return SaveTest.Run();
            if (args.Length > 1 && args[0] == "--check-catalog") return SelfTest.CheckCatalog(args[1]);
            if (args.Length > 0 && args[0] == "--after-update")
            {
                SelfUpdater.FinishUpdate(args);
                args = new string[0];
            }
            else SelfUpdater.Cleanup();

            // Zweiter Start (z. B. durch einen nxm-Link aus dem Browser): an die laufende Instanz weitergeben
            if (!SingleInstance.TryBecomePrimary())
            {
                string msg = args.Length > 0 ? args[0] : "ACTIVATE";
                if (SingleInstance.SendToPrimary(msg)) return 0;
            }

            try
            {
                App.StartArgs = args;
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
                return 0;
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(Settings.Dir);
                    File.WriteAllText(Path.Combine(Settings.Dir, "crash.log"), ex.ToString());
                }
                catch
                {
                }
                throw;
            }
        }

        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
    }
}
