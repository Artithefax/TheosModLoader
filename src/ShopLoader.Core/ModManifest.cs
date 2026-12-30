#pragma warning disable CS0649 // Felder werden von Newtonsoft.Json gesetzt
using System.Collections.Generic;
using Newtonsoft.Json;

namespace ShopLoader.Core
{
    /// <summary>Inhalt von Mods/&lt;id&gt;/mod.json.</summary>
    internal sealed class ModManifest
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("name")] public string Name;
        [JsonProperty("version")] public string Version = "0.0.0";
        [JsonProperty("authors")] public List<string> Authors = new List<string>();
        [JsonProperty("description")] public string Description;

        /// <summary>DLL-Datei relativ zum Mod-Ordner. Standard: &lt;id&gt;.dll. Leer lassen fuer reine Asset-Mods.</summary>
        [JsonProperty("assembly")] public string Assembly;

        /// <summary>Vollstaendiger Klassenname der Mod-Klasse. Fehlt er, sucht der Loader die erste Unterklasse von ShopLoader.Mod.</summary>
        [JsonProperty("entryPoint")] public string EntryPoint;

        /// <summary>Pflicht-Abhaengigkeiten: Mod-ID -> Mindestversion (z. B. "1.2.0").</summary>
        [JsonProperty("dependencies")] public Dictionary<string, string> Dependencies = new Dictionary<string, string>();

        /// <summary>Optionale Reihenfolge: diese Mods (falls vorhanden) vorher laden.</summary>
        [JsonProperty("loadAfter")] public List<string> LoadAfter = new List<string>();

        /// <summary>Minimale ShopLoader-Version.</summary>
        [JsonProperty("loaderVersion")] public string LoaderVersion;
    }
}
