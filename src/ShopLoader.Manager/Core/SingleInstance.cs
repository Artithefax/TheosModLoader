using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Nur eine Instanz des Managers. Ein zweiter Start (z. B. durch einen nxm-Link) gibt seine
    /// Argumente per Named Pipe an die laufende Instanz weiter und beendet sich.
    /// </summary>
    public static class SingleInstance
    {
        private const string Name = "ShopLoaderManager-7c1e";
        private static Mutex _mutex;

        public static event Action<string> MessageReceived;

        public static bool TryBecomePrimary()
        {
            _mutex = new Mutex(true, "Local\\" + Name, out bool created);
            return created;
        }

        public static bool SendToPrimary(string message)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out);
                client.Connect(3000);
                using var w = new StreamWriter(client) { AutoFlush = true };
                w.WriteLine(message);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void StartServer()
        {
            Task.Run(async () =>
            {
                while (true)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        await server.WaitForConnectionAsync().ConfigureAwait(false);
                        using var r = new StreamReader(server);
                        string line = await r.ReadLineAsync().ConfigureAwait(false);
                        if (line != null) MessageReceived?.Invoke(line);
                    }
                    catch
                    {
                        await Task.Delay(500).ConfigureAwait(false);
                    }
                }
            });
        }
    }
}
