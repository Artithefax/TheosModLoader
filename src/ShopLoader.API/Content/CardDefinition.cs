using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace ShopLoader.Content
{
    /// <summary>
    /// Kartenset, in das eine eigene Karte kommt.
    /// Achtung: Tetramon teilt sich die Monsterliste mit Destiny und Ascension,
    /// eine Tetramon-Karte erscheint also auch in diesen Sets.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public enum CardSet
    {
        Tetramon,
        Ghost,
        Megabot,
        FantasyRPG,
        CatJob
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum CardRarity
    {
        Common,
        Rare,
        Epic,
        Legendary
    }

    public sealed class CardStats
    {
        [JsonProperty("hp")] public int HP = 50;
        [JsonProperty("strength")] public int Strength = 10;
        [JsonProperty("vitality")] public int Vitality = 10;
        [JsonProperty("spirit")] public int Spirit = 10;
        [JsonProperty("magic")] public int Magic = 10;
        [JsonProperty("speed")] public int Speed = 10;
    }

    public sealed class CardText
    {
        [JsonProperty("name")] public string Name;
        [JsonProperty("description")] public string Description;
    }

    /// <summary>
    /// Beschreibung einer eigenen Karte. Entweder als JSON in Mods/&lt;mod&gt;/cards/*.json
    /// oder per Code mit Context.RegisterCard(...).
    /// </summary>
    public sealed class CardDefinition
    {
        /// <summary>Eindeutig innerhalb des Mods, nur Kleinbuchstaben, Ziffern, - und _.</summary>
        [JsonProperty("id")] public string Id;

        [JsonProperty("name")] public string Name;
        [JsonProperty("description")] public string Description = "";
        [JsonProperty("artist")] public string Artist = "";
        [JsonProperty("set")] public CardSet Set = CardSet.Tetramon;
        [JsonProperty("rarity")] public CardRarity Rarity = CardRarity.Common;

        /// <summary>Element wie im Spiel: Fire, Earth, Water, Wind (Standard: Fire).</summary>
        [JsonProperty("element")] public string Element = "Fire";

        /// <summary>Bilddatei (PNG oder JPG), relativ zum Mod-Ordner.</summary>
        [JsonProperty("image")] public string Image;

        [JsonProperty("stats")] public CardStats Stats = new CardStats();

        /// <summary>Uebersetzungen nach Sprachcode, z. B. "en", "de", "fr". Fehlt eine Sprache, gilt name/description.</summary>
        [JsonProperty("translations")] public Dictionary<string, CardText> Translations = new Dictionary<string, CardText>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Wird vom Loader gesetzt.</summary>
        [JsonIgnore] public string ModId { get; internal set; }

        /// <summary>Vom Loader vergebene Spiel-ID (Wert fuer EMonsterType). Bleibt pro Installation stabil.</summary>
        [JsonIgnore] public int GameId { get; internal set; }

        /// <summary>Basisordner fuer relative Bildpfade. Wird vom Loader gesetzt.</summary>
        [JsonIgnore] public string BaseDirectory { get; internal set; }

        [JsonIgnore] public string FullId => ModId + ":" + Id;

        public string GetName(string languageCode)
            => Translations != null && languageCode != null && Translations.TryGetValue(languageCode, out var t) && !string.IsNullOrEmpty(t.Name) ? t.Name : Name;

        public string GetDescription(string languageCode)
            => Translations != null && languageCode != null && Translations.TryGetValue(languageCode, out var t) && t.Description != null ? t.Description : Description;
    }

    /// <summary>Vom Loader-Kern bereitgestellt.</summary>
    public interface ICardRegistry
    {
        CardDefinition Register(string modId, CardDefinition card);
        IReadOnlyList<CardDefinition> All { get; }
    }
}
