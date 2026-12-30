using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using I2.Loc;
using ShopLoader.Content;
using UnityEngine;

namespace ShopLoader.Core.Content
{
    /// <summary>
    /// Bringt eigene Karten ins Spiel. Spielspezifisch, haengt an:
    ///  - InventoryBase.GetShownMonsterList: beim ersten Aufruf werden die Karten an die Monsterlisten angehaengt.
    ///    Alles im Spiel (Packs, Sammelalbum, Preise, Spielstand-Indizes) liest diese Listen.
    ///  - InventoryBase.GetMonsterData: liefert fuer unsere IDs unsere MonsterData.
    ///  - MonsterData.GetName / GetDescription: eigene Texte statt Uebersetzungsschluessel.
    /// </summary>
    internal static class CardInjector
    {
        private static readonly ILog Log = Logger.For("Cards");
        private static readonly Dictionary<int, MonsterData> Custom = new Dictionary<int, MonsterData>();
        private static readonly Dictionary<MonsterData, CardDefinition> Definitions = new Dictionary<MonsterData, CardDefinition>();
        private static readonly Dictionary<MonsterData, string> Placeholders = new Dictionary<MonsterData, string>();
        private static readonly MethodInfo CloneMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        private static bool _injected;
        private static bool _injecting;
        private static Sprite _placeholderSprite;

        public static void Install(Harmony harmony)
        {
            var self = typeof(CardInjector);
            harmony.Patch(AccessTools.Method(typeof(InventoryBase), nameof(InventoryBase.GetShownMonsterList)),
                prefix: new HarmonyMethod(self, nameof(BeforeGetShownMonsterList)));
            harmony.Patch(AccessTools.Method(typeof(InventoryBase), nameof(InventoryBase.GetMonsterData), new[] { typeof(EMonsterType) }),
                prefix: new HarmonyMethod(self, nameof(BeforeGetMonsterData)));
            harmony.Patch(AccessTools.Method(typeof(CardUI), nameof(CardUI.SetCardUI), new[] { typeof(CardData) }),
                postfix: new HarmonyMethod(self, nameof(AfterSetCardUI)));
            harmony.Patch(AccessTools.Method(typeof(MonsterData), nameof(MonsterData.GetName)),
                prefix: new HarmonyMethod(self, nameof(BeforeGetName)));
            harmony.Patch(AccessTools.Method(typeof(MonsterData), nameof(MonsterData.GetDescription)),
                prefix: new HarmonyMethod(self, nameof(BeforeGetDescription)));
            Log.Info("Karten-Hooks aktiv");
        }

        internal static void EnsureInjected() => BeforeGetShownMonsterList();

        private static void BeforeGetShownMonsterList()
        {
            if (_injected || _injecting) return;
            _injecting = true;
            try
            {
                Inject();
            }
            catch (Exception ex)
            {
                Log.Error("Eigene Karten konnten nicht eingefuegt werden", ex);
            }
            finally
            {
                _injected = true;
                _injecting = false;
                CardRegistry.Instance.Frozen = true;
            }
        }

        private static bool BeforeGetMonsterData(EMonsterType monsterType, ref MonsterData __result)
        {
            if ((int)monsterType >= CardRegistry.FirstGameId)
            {
                BeforeGetShownMonsterList();
                if (Custom.TryGetValue((int)monsterType, out var data))
                {
                    __result = data;
                    return false;
                }
                // Unbekannte ID aus einem Spielstand: Platzhalter statt Absturz
                __result = MakePlaceholder((int)monsterType, CardSet.Tetramon, "unbekannt");
                return false;
            }
            return true;
        }

        /// <summary>Kartennummer fuer eigene Karten aus der Position in der Monsterliste berechnen (statt aus der riesigen ID).</summary>
        private static void AfterSetCardUI(CardUI __instance, CardData cardData)
        {
            if (cardData == null || (int)cardData.monsterType < CardRegistry.FirstGameId || __instance.m_NumberText == null) return;
            try
            {
                var shown = InventoryBase.GetShownMonsterList(cardData.expansionType);
                int pos = shown.IndexOf(cardData.monsterType);
                if (pos < 0) return;
                int num = pos * CPlayerData.GetCardAmountPerMonsterType(cardData.expansionType) + (int)cardData.borderType + 1;
                if (cardData.isFoil) num += 6;
                __instance.m_NumberText.text = num.ToString("000");
            }
            catch
            {
                // nur Kosmetik
            }
        }

        private static bool BeforeGetName(MonsterData __instance, ref string __result)
        {
            if (Definitions.TryGetValue(__instance, out var def))
            {
                __result = def.GetName(Language());
                return false;
            }
            if (Placeholders.TryGetValue(__instance, out var missing))
            {
                __result = "Fehlende Karte";
                return false;
            }
            return true;
        }

        private static bool BeforeGetDescription(MonsterData __instance, ref string __result)
        {
            if (Definitions.TryGetValue(__instance, out var def))
            {
                __result = def.GetDescription(Language()) ?? "";
                return false;
            }
            if (Placeholders.TryGetValue(__instance, out var missing))
            {
                __result = $"Diese Karte stammt aus einem Mod, der fehlt: {missing}";
                return false;
            }
            return true;
        }

        private static string Language()
        {
            try { return LocalizationManager.CurrentLanguageCode; } catch { return null; }
        }

        private static void Inject()
        {
            var registry = CardRegistry.Instance;
            var defsById = registry.All.ToDictionary(c => c.GameId);

            // Alle jemals vergebenen IDs in fester Reihenfolge. Fehlende Mods bekommen Platzhalter,
            // damit die Positionen (= Speicher-Indizes) der anderen Karten gleich bleiben.
            var entries = registry.MapEntries.OrderBy(e => e.GameId).ToList();
            if (entries.Count == 0)
            {
                Log.Info("Keine eigenen Karten");
                return;
            }

            int added = 0, missing = 0;
            foreach (var entry in entries)
            {
                if (!Enum.TryParse(entry.Set, out CardSet set)) set = CardSet.Tetramon;
                List<EMonsterType> shown = InventoryBase.GetShownMonsterList(ToExpansion(set));
                var monsterType = (EMonsterType)entry.GameId;

                MonsterData data;
                if (defsById.TryGetValue(entry.GameId, out var def))
                {
                    data = Build(def, shown);
                    added++;
                }
                else
                {
                    data = MakePlaceholder(entry.GameId, set, entry.FullId.Split(':')[0]);
                    missing++;
                }
                Custom[entry.GameId] = data;
                if (!shown.Contains(monsterType)) shown.Add(monsterType);
            }

            int capacity = 2000;
            foreach (CardSet set in Enum.GetValues(typeof(CardSet)))
            {
                var exp = ToExpansion(set);
                int used = InventoryBase.GetShownMonsterList(exp).Count * CPlayerData.GetCardAmountPerMonsterType(exp);
                if (used > capacity)
                    Log.Error($"Set {set} hat zu viele Karten ({used} Plaetze, Spiel speichert {capacity}). Ueberzaehlige werden nicht gespeichert.");
            }

            Log.Info($"{added} eigene Karten im Spiel" + (missing > 0 ? $", {missing} Platzhalter fuer fehlende Mods" : ""));
        }

        /// <summary>Testhilfe: legt von jeder eigenen Karte ein Exemplar (Basis-Rahmen, ohne Foil) ins Sammelalbum.</summary>
        public static int GiveAllToPlayer()
        {
            BeforeGetShownMonsterList();
            int n = 0;
            foreach (var def in CardRegistry.Instance.All)
            {
                if (!Custom.ContainsKey(def.GameId)) continue;
                var card = new CardData
                {
                    expansionType = ToExpansion(def.Set),
                    monsterType = (EMonsterType)def.GameId,
                    borderType = ECardBorderType.Base,
                    isFoil = false,
                    isNew = true
                };
                CPlayerData.AddCard(card, 1);
                n++;
                try
                {
                    var shown = InventoryBase.GetShownMonsterList(card.expansionType);
                    int idx = CPlayerData.GetCardSaveIndex(card);
                    Log.Info($"  {def.FullId}: Listenplatz {shown.IndexOf(card.monsterType) + 1}/{shown.Count}, Speicherindex {idx}, " +
                             $"Anzahl jetzt {CPlayerData.GetCardAmountByIndex(idx, card.expansionType, false)}, " +
                             $"Album-Seite (Standard) {idx / CPlayerData.GetCardAmountPerMonsterType(card.expansionType) + 1}");
                }
                catch (Exception ex)
                {
                    Log.Warn($"  Diagnose fuer {def.FullId} fehlgeschlagen: {ex.Message}");
                }
            }
            Log.Info($"Test: {n} eigene Karten ins Sammelalbum gelegt");
            return n;
        }

        private static MonsterData Build(CardDefinition def, List<EMonsterType> shownVanilla)
        {
            ERarity rarity = (ERarity)(int)def.Rarity;
            MonsterData template = FindTemplate(shownVanilla, rarity);
            var data = (MonsterData)CloneMethod.Invoke(template, null);

            data.MonsterType = (EMonsterType)def.GameId;
            data.NextEvolution = EMonsterType.None;
            data.PreviousEvolution = EMonsterType.None;
            data.Name = def.Name;
            data.Description = def.Description ?? "";
            data.ArtistName = def.Artist ?? "";
            data.ArtistNameList = new List<string>();
            data.Rarity = rarity;
            data.IconList = new List<Sprite>();
            data.BGList = new List<Sprite>();
            data.GenericTextList = template.GenericTextList != null ? new List<string>(template.GenericTextList) : new List<string>();
            data.Roles = template.Roles != null ? new List<EMonsterRole>(template.Roles) : new List<EMonsterRole>();
            data.SkillList = template.SkillList != null ? new List<ESkill>(template.SkillList) : new List<ESkill>();

            if (!string.IsNullOrEmpty(def.Element) && Enum.TryParse(def.Element, true, out EElementIndex element))
                data.ElementIndex = element;
            else if (!string.IsNullOrEmpty(def.Element))
                Log.Warn($"{def.FullId}: Element \"{def.Element}\" unbekannt, nehme {template.ElementIndex}");

            var stats = template.BaseStats;
            var s = def.Stats ?? new CardStats();
            stats.FireElement = 0; stats.EarthElement = 0; stats.WaterElement = 0; stats.WindElement = 0;
            stats.HP = s.HP; stats.Strength = s.Strength; stats.Vitality = s.Vitality;
            stats.Spirit = s.Spirit; stats.Magic = s.Magic; stats.Speed = s.Speed;
            data.BaseStats = stats;

            Sprite sprite = LoadSprite(def);
            data.Icon = sprite ?? PlaceholderSprite();
            data.GhostIcon = data.Icon;

            Definitions[data] = def;
            return data;
        }

        private static MonsterData FindTemplate(List<EMonsterType> shown, ERarity rarity)
        {
            MonsterData first = null;
            foreach (var type in shown)
            {
                if ((int)type >= CardRegistry.FirstGameId) continue;
                var d = InventoryBase.GetMonsterData(type);
                if (d == null) continue;
                first ??= d;
                if (d.Rarity == rarity) return d;
            }
            return first ?? throw new InvalidOperationException("Keine Vorlage fuer eigene Karte gefunden");
        }

        private static MonsterData MakePlaceholder(int gameId, CardSet set, string modId)
        {
            if (Custom.TryGetValue(gameId, out var existing)) return existing;
            var shown = InventoryBase.GetShownMonsterList(ToExpansion(set));
            var template = FindTemplate(shown, ERarity.Common);
            var data = (MonsterData)CloneMethod.Invoke(template, null);
            data.MonsterType = (EMonsterType)gameId;
            data.NextEvolution = EMonsterType.None;
            data.PreviousEvolution = EMonsterType.None;
            data.Rarity = ERarity.Common;
            data.IconList = new List<Sprite>();
            data.BGList = new List<Sprite>();
            data.ArtistNameList = new List<string>();
            data.ArtistName = "";
            data.Icon = PlaceholderSprite();
            data.GhostIcon = data.Icon;
            Placeholders[data] = modId;
            Custom[gameId] = data;
            return data;
        }

        private static Sprite LoadSprite(CardDefinition def)
        {
            if (string.IsNullOrEmpty(def.Image)) return null;
            string path = Path.IsPathRooted(def.Image) ? def.Image : Path.Combine(def.BaseDirectory ?? "", def.Image);
            try
            {
                if (!File.Exists(path))
                {
                    Log.Warn($"{def.FullId}: Bild nicht gefunden: {path}");
                    return null;
                }
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = def.FullId, wrapMode = TextureWrapMode.Clamp };
                if (!LoadImage(tex, File.ReadAllBytes(path)))
                {
                    Log.Warn($"{def.FullId}: Bild konnte nicht gelesen werden: {path}");
                    return null;
                }
                var sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                sprite.name = def.FullId;
                return sprite;
            }
            catch (Exception ex)
            {
                Log.Error($"{def.FullId}: Bild-Fehler", ex);
                return null;
            }
        }

        // Per Reflection, weil Unity 6 zusaetzlich eine Span-Variante hat, die gegen net472 nicht kompiliert.
        private static readonly MethodInfo LoadImageMethod = typeof(ImageConversion).GetMethod(
            "LoadImage", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) }, null);

        private static bool LoadImage(Texture2D tex, byte[] data)
            => (bool)LoadImageMethod.Invoke(null, new object[] { tex, data, false });

        private static Sprite PlaceholderSprite()
        {
            if (_placeholderSprite != null) return _placeholderSprite;
            var tex = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            var pixels = new Color32[64 * 64];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                    pixels[y * 64 + x] = ((x / 8 + y / 8) % 2 == 0) ? new Color32(200, 0, 200, 255) : new Color32(30, 30, 30, 255);
            tex.SetPixels32(pixels);
            tex.Apply();
            _placeholderSprite = Sprite.Create(tex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 100f);
            return _placeholderSprite;
        }

        internal static ECardExpansionType ToExpansion(CardSet set)
        {
            switch (set)
            {
                case CardSet.Ghost: return ECardExpansionType.Ghost;
                case CardSet.Megabot: return ECardExpansionType.Megabot;
                case CardSet.FantasyRPG: return ECardExpansionType.FantasyRPG;
                case CardSet.CatJob: return ECardExpansionType.CatJob;
                default: return ECardExpansionType.Tetramon;
            }
        }
    }
}
