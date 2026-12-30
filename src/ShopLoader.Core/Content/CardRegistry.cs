using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShopLoader.Content;

namespace ShopLoader.Core.Content
{
    /// <summary>
    /// Sammelt eigene Karten und vergibt stabile Spiel-IDs.
    /// Die Zuordnung "mod:karte" -> ID liegt in ShopLoader/config/card_ids.json und wird nur ergaenzt,
    /// nie umsortiert. So bleiben Sammlungen in Spielstaenden an der richtigen Karte.
    /// </summary>
    internal sealed class CardRegistry : ICardRegistry
    {
        public const int FirstGameId = 100000;
        private static readonly Regex IdPattern = new Regex("^[a-z0-9_-]+$");
        private static readonly ILog Log = Logger.For("Cards");

        public static readonly CardRegistry Instance = new CardRegistry();

        private readonly List<CardDefinition> _cards = new List<CardDefinition>();
        private IdMap _map;
        private string _mapPath;

        /// <summary>true, sobald die Karten ins Spiel uebernommen wurden. Danach keine neuen mehr.</summary>
        public bool Frozen { get; set; }

        public IReadOnlyList<CardDefinition> All => _cards;

        public void Init(string configDir)
        {
            _mapPath = Path.Combine(configDir, "card_ids.json");
            _map = IdMap.Load(_mapPath);
            ShopLoaderApi.CardRegistry = this;
        }

        public IEnumerable<IdMap.Entry> MapEntries => _map.Entries;

        public CardDefinition Register(string modId, CardDefinition card)
        {
            if (card == null) throw new ArgumentNullException(nameof(card));
            if (Frozen) throw new InvalidOperationException($"Karte {modId}:{card.Id} kommt zu spaet. Karten nur in OnLoad registrieren.");
            if (string.IsNullOrWhiteSpace(card.Id) || !IdPattern.IsMatch(card.Id))
                throw new ArgumentException($"Karten-ID \"{card.Id}\" ungueltig (nur a-z, 0-9, - und _)");
            if (string.IsNullOrWhiteSpace(card.Name)) card.Name = card.Id;

            card.ModId = modId;
            if (_cards.Any(c => c.FullId == card.FullId))
                throw new InvalidOperationException($"Karte {card.FullId} ist schon registriert");

            card.GameId = _map.GetOrAssign(card.FullId, card.Set.ToString());
            _map.Save(_mapPath);
            _cards.Add(card);
            Log.Info($"Karte registriert: {card.FullId} \"{card.Name}\" ({card.Set}, {card.Rarity}) -> ID {card.GameId}");
            return card;
        }

        /// <summary>Liest alle cards/*.json eines Mods. Eine Datei darf eine Karte oder eine Liste enthalten.</summary>
        public int LoadFromModDirectory(ModInfo mod)
        {
            string dir = Path.Combine(mod.Directory, "cards");
            if (!Directory.Exists(dir)) return 0;

            int count = 0;
            foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    JToken token = JToken.Parse(File.ReadAllText(file));
                    var list = token is JArray arr
                        ? arr.ToObject<List<CardDefinition>>()
                        : new List<CardDefinition> { token.ToObject<CardDefinition>() };
                    foreach (var card in list)
                    {
                        card.BaseDirectory = mod.Directory;
                        Register(mod.Id, card);
                        count++;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"{mod.Id}: Karte aus {Path.GetFileName(file)} nicht geladen: {ex.Message}");
                }
            }
            return count;
        }

        internal sealed class IdMap
        {
            public sealed class Entry
            {
                [JsonProperty("id")] public string FullId;
                [JsonProperty("gameId")] public int GameId;
                [JsonProperty("set")] public string Set;
            }

            [JsonProperty("cards")] public List<Entry> Entries = new List<Entry>();

            public int GetOrAssign(string fullId, string set)
            {
                var e = Entries.FirstOrDefault(x => x.FullId == fullId);
                if (e != null)
                {
                    if (e.Set != set)
                    {
                        Log.Warn($"{fullId} wechselt das Set von {e.Set} nach {set}. Bereits gesammelte Exemplare koennen falsch zugeordnet werden.");
                        e.Set = set;
                    }
                    return e.GameId;
                }
                int next = Entries.Count == 0 ? FirstGameId : Math.Max(FirstGameId, Entries.Max(x => x.GameId) + 1);
                Entries.Add(new Entry { FullId = fullId, GameId = next, Set = set });
                return next;
            }

            public static IdMap Load(string path)
            {
                try
                {
                    if (File.Exists(path)) return JsonConvert.DeserializeObject<IdMap>(File.ReadAllText(path)) ?? new IdMap();
                }
                catch (Exception ex)
                {
                    Log.Error($"card_ids.json defekt ({ex.Message}). Lege Sicherung an und starte neu.");
                    try { File.Copy(path, path + ".broken", true); } catch { }
                }
                return new IdMap();
            }

            public void Save(string path)
            {
                File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
            }
        }
    }
}
