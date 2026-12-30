using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Für kostenlose Nexus-Konten ohne nxm-Knopf: Der Manager öffnet die Dateiseite und wartet, bis die
    /// passende Datei im Downloads-Ordner fertig ist. Dann installiert er sie mit den Nexus-Angaben.
    ///
    /// Nexus benennt Downloads heute oft anders als der Dateiname in der API, z. B.
    /// "Black and White Era - All-in-One 1887 1.2.1 2026-11-19T14-30Z X7InkXsFw.zip" (Name, Mod-ID, Version, Zeit, Zufall).
    /// Erkannt wird deshalb: exakter Name, Name mit " (1)", oder die Mod-ID als eigenes Wort im Dateinamen.
    /// Große Downloads (gedrosselt 1,5 MB/s) dürfen beliebig lange dauern, solange die Datei wächst.
    /// </summary>
    public sealed class DownloadWatcher : IDisposable
    {
        private sealed class Expectation
        {
            public string FileName;
            public InstallSource Source;
            public DateTime Since;
            public bool Busy;
        }

        private static readonly string[] ArchiveExt = { ".zip", ".7z", ".rar", ".dll" };
        private static readonly string[] TempExt = { ".crdownload", ".part", ".tmp", ".download", ".partial" };

        private readonly object _lock = new object();
        private readonly List<Expectation> _expected = new List<Expectation>();
        private FileSystemWatcher _fsw;

        public event Action<string, InstallSource> FileReady;
        /// <summary>Fortschritt eines laufenden Browser-Downloads (Dateiname, Bytes bisher).</summary>
        public event Action<string, long> Progress;

        public static string DownloadsDir
        {
            get
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, "Downloads");
            }
        }

        public void Expect(string fileName, InstallSource source)
        {
            if (source?.NexusFileId == null && string.IsNullOrEmpty(fileName)) return;
            lock (_lock)
            {
                _expected.RemoveAll(e => e.Source?.NexusFileId != null && e.Source.NexusFileId == source?.NexusFileId);
                _expected.Add(new Expectation { FileName = fileName, Source = source, Since = DateTime.Now.AddSeconds(-5) });
            }
            EnsureWatching();
            // Liegt die Datei schon im Downloads-Ordner (z. B. früher heruntergeladen)? Dann gleich nehmen.
            try
            {
                var existing = Directory.Exists(DownloadsDir)
                    ? new DirectoryInfo(DownloadsDir).GetFiles().Where(f => IsArchive(f.Name) && MatchesStrict(f.Name, fileName, source))
                        .OrderByDescending(f => f.LastWriteTime).FirstOrDefault()
                    : null;
                if (existing != null) Check(existing.FullName, allowOld: true);
            }
            catch { }
        }

        /// <summary>Erwartung für eine Nexus-Datei entfernen (z. B. weil sie anders installiert wurde).</summary>
        public void Forget(int fileId)
        {
            lock (_lock) _expected.RemoveAll(e => e.Source?.NexusFileId == fileId);
        }

        private void EnsureWatching()
        {
            if (_fsw != null || !Directory.Exists(DownloadsDir)) return;
            _fsw = new FileSystemWatcher(DownloadsDir) { IncludeSubdirectories = false, EnableRaisingEvents = true };
            _fsw.Created += (_, e) => Check(e.FullPath, false);
            _fsw.Renamed += (_, e) => Check(e.FullPath, false);
            _fsw.Changed += (_, e) => Check(e.FullPath, false);
        }

        private static bool IsArchive(string name) => ArchiveExt.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase));

        /// <summary>Exakter Name, "Name (1).zip" oder Mod-ID als eigenes Wort plus passende Version.</summary>
        public static bool MatchesStrict(string name, string expectedName, InstallSource source)
        {
            if (!string.IsNullOrEmpty(expectedName))
            {
                if (string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase)) return true;
                string stem = Path.GetFileNameWithoutExtension(expectedName), ext = Path.GetExtension(expectedName);
                if (Regex.IsMatch(name, "^" + Regex.Escape(stem) + @" ?\(\d+\)" + Regex.Escape(ext) + "$", RegexOptions.IgnoreCase)) return true;
            }
            if (source?.NexusModId != null)
            {
                string n = Path.GetFileNameWithoutExtension(name);
                var tokens = Regex.Split(n, @"[\s_]+");
                int idx = Array.IndexOf(tokens, source.NexusModId.Value.ToString());
                if (idx > 0)
                {
                    string v = source.Version?.Trim().TrimStart('v', 'V');
                    // Version steht direkt hinter der Mod-ID; fehlt sie oder passt sie, gilt die Datei
                    if (string.IsNullOrEmpty(v) || idx + 1 >= tokens.Length) return true;
                    string tv = tokens[idx + 1].TrimStart('v', 'V').Replace('-', '.');
                    return string.Equals(tv, v, StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(tv, @"^\d");
                }
            }
            return false;
        }

        private Expectation Find(string name, DateTime created, bool allowOld)
        {
            lock (_lock)
            {
                _expected.RemoveAll(e => e.Since < DateTime.Now.AddHours(-6));
                var hit = _expected.FirstOrDefault(e => !e.Busy && MatchesStrict(name, e.FileName, e.Source));
                if (hit != null) return hit;
                // Notlösung: Wird genau eine Datei erwartet und taucht ein neues Archiv auf, ist es diese.
                var open = _expected.Where(e => !e.Busy).ToList();
                if (!allowOld && open.Count == 1 && created >= open[0].Since) return open[0];
                return null;
            }
        }

        private void Check(string path, bool allowOld)
        {
            string name = Path.GetFileName(path);
            if (TempExt.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase)) || !IsArchive(name)) return;
            DateTime created;
            try { created = File.GetCreationTime(path); } catch { return; }
            Expectation exp;
            lock (_lock)
            {
                exp = Find(name, created, allowOld);
                if (exp == null) return;
                exp.Busy = true;
            }
            Task.Run(async () =>
            {
                // Warten, bis der Browser fertig ist: Datei nicht leer, nicht mehr gesperrt, Größe 3 s unverändert,
                // und keine .crdownload/.part-Datei mehr daneben. Solange die Datei wächst, wird beliebig lange gewartet.
                long last = -1;
                int stable = 0;
                DateTime lastChange = DateTime.Now;
                while (DateTime.Now - lastChange < TimeSpan.FromMinutes(20))
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    try
                    {
                        var fi = new FileInfo(path);
                        if (!fi.Exists) { if (DateTime.Now - lastChange > TimeSpan.FromMinutes(2)) break; continue; }
                        bool tempBeside = TempExt.Any(x => File.Exists(path + x));
                        if (fi.Length != last || tempBeside)
                        {
                            if (fi.Length != last) { lastChange = DateTime.Now; Progress?.Invoke(name, fi.Length); }
                            last = fi.Length;
                            stable = 0;
                            continue;
                        }
                        if (fi.Length == 0 || ++stable < 3) continue;
                        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { }
                        lock (_lock) _expected.Remove(exp);
                        FileReady?.Invoke(path, exp.Source);
                        return;
                    }
                    catch (IOException)
                    {
                        lastChange = DateTime.Now; // noch gesperrt: Browser schreibt noch
                    }
                    catch (UnauthorizedAccessException) { }
                }
                lock (_lock) exp.Busy = false; // aufgegeben, ein späteres Ereignis darf es erneut versuchen
            });
        }

        public bool IsWaiting { get { lock (_lock) return _expected.Count > 0; } }

        public void Dispose() => _fsw?.Dispose();
    }
}
