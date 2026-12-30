using System;
using System.IO;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace ShopLoader.Manager.Core
{
    public static class ArchiveTools
    {
        public static readonly string[] Extensions = { ".zip", ".7z", ".rar" };

        public static bool IsArchive(string path) =>
            Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        /// <summary>ZIP, 7z oder RAR entpacken. Einträge, die aus dem Zielordner herausführen, werden abgelehnt.</summary>
        public static void Extract(string archivePath, string targetDir)
        {
            string root = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            using var archive = ArchiveFactory.OpenArchive(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;
                string rel = entry.Key.Replace('\\', '/').TrimStart('/');
                string target = Path.GetFullPath(Path.Combine(root, rel));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Archiv enthält einen ungültigen Pfad: " + entry.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.WriteToFile(target, new ExtractionOptions { Overwrite = true });
            }
        }
    }
}
