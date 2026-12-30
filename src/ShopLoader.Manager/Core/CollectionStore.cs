using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ShopLoader.Manager.Core
{
    /// <summary>
    /// Merkt sich die offene Kollektion (Mods, Auswahl, Fortschritt) in %APPDATA%\ShopLoaderManager\collection.json,
    /// damit sie nach einem Neustart des Managers ohne neuen Link weiterläuft.
    /// </summary>
    public static class CollectionStore
    {
        public sealed class SavedItem
        {
            public CollectionEntry Entry { get; set; }
            public bool Include { get; set; }
            public string State { get; set; }
            public string Error { get; set; }
        }

        public sealed class SavedCollection
        {
            public string Name { get; set; }
            public string Summary { get; set; }
            public string Slug { get; set; }
            public string Game { get; set; }
            public int Revision { get; set; }
            public DateTime SavedAt { get; set; }
            public List<SavedItem> Items { get; set; } = new List<SavedItem>();
        }

        private static string FilePath => Path.Combine(Settings.Dir, "collection.json");

        public static void Save(SavedCollection c)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(c, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, true);
            }
            catch
            {
                // nicht kritisch
            }
        }

        public static SavedCollection Load()
        {
            try
            {
                return File.Exists(FilePath) ? JsonSerializer.Deserialize<SavedCollection>(File.ReadAllText(FilePath)) : null;
            }
            catch
            {
                return null;
            }
        }

        public static void Clear()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }
    }
}
