using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Verknüpfung für nxm://-Links (Knopf "Mod Manager Download" auf Nexus). Unter HKCU, ohne Adminrechte.
    /// Der vorher eingetragene Handler (z. B. Vortex) wird gemerkt; Links für andere Spiele gehen an ihn weiter.
    /// </summary>
    public static class NxmProtocol
    {
        private const string KeyPath = @"Software\Classes\nxm";

        public static string OwnCommand => $"\"{Environment.ProcessPath}\" \"%1\"";

        public static string CurrentCommand()
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                using var k = Registry.ClassesRoot.OpenSubKey(@"nxm\shell\open\command");
                return k?.GetValue(null) as string;
            }
            catch
            {
                return null;
            }
        }

        public static bool IsRegistered()
        {
            string cmd = CurrentCommand();
            return cmd != null && Environment.ProcessPath != null &&
                   cmd.IndexOf(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Befehl gehört zu diesem Manager, auch unter dem früheren EXE-Namen ShopLoaderManager.</summary>
        public static bool IsOwnCommand(string command) =>
            command != null && (command.IndexOf("TheosModLoader", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                command.IndexOf("ShopLoaderManager", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>nxm-Links öffnen noch eine andere (ältere) EXE dieses Managers.</summary>
        public static bool PointsToOlderManager() => IsOwnCommand(CurrentCommand()) && !IsRegistered();

        /// <summary>Trägt den Manager ein. Liefert den bisherigen Befehl (null, wenn keiner oder schon der Manager).</summary>
        public static string Register()
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("nxm-Links gibt es nur unter Windows.");
            string previous = IsRegistered() ? null : CurrentCommand();
            using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                k.SetValue(null, "URL:NXM Protocol");
                k.SetValue("URL Protocol", "");
            }
            using (var icon = Registry.CurrentUser.CreateSubKey(KeyPath + @"\DefaultIcon"))
                icon.SetValue(null, $"\"{Environment.ProcessPath}\",0");
            using (var cmd = Registry.CurrentUser.CreateSubKey(KeyPath + @"\shell\open\command"))
                cmd.SetValue(null, OwnCommand);
            return previous;
        }

        /// <summary>Gibt nxm-Links an den vorherigen Handler zurück (oder entfernt den Eintrag).</summary>
        public static void Unregister(string previousCommand)
        {
            if (!OperatingSystem.IsWindows()) return;
            if (!string.IsNullOrEmpty(previousCommand))
            {
                using var cmd = Registry.CurrentUser.CreateSubKey(KeyPath + @"\shell\open\command");
                cmd.SetValue(null, previousCommand);
            }
            else
            {
                Registry.CurrentUser.DeleteSubKeyTree(KeyPath, false);
            }
        }

        /// <summary>Startet einen gespeicherten Handler-Befehl wie "C:\...\Vortex.exe" -d "%1" mit dem Link.</summary>
        public static void Forward(string command, string link)
        {
            if (string.IsNullOrWhiteSpace(command)) throw new InvalidOperationException("Kein anderer Mod-Manager für nxm-Links eingetragen.");
            var m = Regex.Match(command.Trim(), "^\"(?<exe>[^\"]+)\"\\s*(?<args>.*)$");
            string exe, args;
            if (m.Success) { exe = m.Groups["exe"].Value; args = m.Groups["args"].Value; }
            else
            {
                int sp = command.IndexOf(' ');
                exe = sp < 0 ? command : command.Substring(0, sp);
                args = sp < 0 ? "\"%1\"" : command.Substring(sp + 1);
            }
            args = args.Contains("%1") ? args.Replace("%1", link) : args + " \"" + link + "\"";
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
        }
    }
}
