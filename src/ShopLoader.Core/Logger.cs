using System;
using System.IO;
using System.Text;

namespace ShopLoader.Core
{
    /// <summary>Einfacher Datei-Logger. Schreibt nach ShopLoader/logs/latest.log.</summary>
    internal static class Logger
    {
        private static readonly object Sync = new object();
        private static StreamWriter _writer;

        /// <summary>Wird true, sobald Unity bereit ist; dann geht jede Zeile auch ins Unity-Log.</summary>
        public static bool ForwardToUnity { get; set; }

        public static void Init(string file)
        {
            lock (Sync)
            {
                try
                {
                    if (File.Exists(file))
                    {
                        string previous = Path.Combine(Path.GetDirectoryName(file), "previous.log");
                        File.Copy(file, previous, true);
                    }
                    _writer = new StreamWriter(new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false))
                    {
                        AutoFlush = true
                    };
                }
                catch
                {
                    _writer = null;
                }
            }
        }

        public static ILog For(string source) => new SourceLog(source);

        public static void Write(string level, string source, string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level,-5}] [{source}] {message}";
            lock (Sync)
            {
                _writer?.WriteLine(line);
            }
            if (ForwardToUnity)
            {
                try
                {
                    UnityLogBridge.Log(level, line);
                }
                catch
                {
                    // Unity-Log ist optional
                }
            }
        }

        private sealed class SourceLog : ILog
        {
            private readonly string _source;
            public SourceLog(string source) { _source = source; }
            public void Debug(string message) => Write("DEBUG", _source, message);
            public void Info(string message) => Write("INFO", _source, message);
            public void Warn(string message) => Write("WARN", _source, message);
            public void Error(string message) => Write("ERROR", _source, message);
            public void Error(string message, Exception exception) => Write("ERROR", _source, message + Environment.NewLine + exception);
        }
    }

    internal static class UnityLogBridge
    {
        public static void Log(string level, string line)
        {
            if (level == "ERROR") UnityEngine.Debug.LogError(line);
            else if (level == "WARN") UnityEngine.Debug.LogWarning(line);
            else UnityEngine.Debug.Log(line);
        }
    }
}
