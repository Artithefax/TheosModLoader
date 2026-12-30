using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using UnityEngine;

namespace ShopLoader.Core.Content
{
    /// <summary>
    /// Haelt Mod-Karten aus dem Spielstand des Spiels heraus.
    ///
    /// Beim Speichern (CSaveLoad.Save) werden alle Daten, die zu Mod-Karten gehoeren, kurz aus dem Spielzustand
    /// entfernt, in eine eigene Datei geschrieben (persistentDataPath/ShopLoader/slot{N}.json) und nach dem
    /// Speichern sofort wieder eingesetzt. Der Spielstand des Spiels enthaelt dadurch nur Vanilla-Daten:
    /// Er bleibt ladbar, wenn ShopLoader entfernt wird oder ein Spiel-Update neue Karten einfuegt.
    ///
    /// Beim Laden (CGameData.PropagateLoadData) wird die eigene Datei wieder eingespielt, und zwar an den
    /// aktuellen Positionen der Karten. Karten werden ueber ihre Mod-ID (mod:karte) gefunden, nicht ueber Indizes.
    /// </summary>
    internal static class SaveGuard
    {
        private const int FormatVersion = 1;
        private static readonly ILog Log = Logger.For("SaveGuard");

        // Sammlungslisten in CPlayerData: Namensendung -> Erweiterung, deren Monsterliste die Indizes bestimmt.
        private static readonly (string Key, ECardExpansionType Exp)[] CollectionKeys =
        {
            ("", ECardExpansionType.Tetramon),
            ("Destiny", ECardExpansionType.Destiny),
            ("Ascension", ECardExpansionType.Ascension),
            ("Ghost", ECardExpansionType.Ghost),
            ("GhostBlack", ECardExpansionType.Ghost),
            ("Megabot", ECardExpansionType.Megabot),
            ("FantasyRPG", ECardExpansionType.FantasyRPG),
            ("CatJob", ECardExpansionType.CatJob),
        };

        // Listen mit int-Werten, die Monster-IDs enthalten
        private static readonly HashSet<string> IntMonsterLists = new HashSet<string> { "m_ChampionCardCollectedList" };

        // Listen, deren Index ein fester Platz ist (Regalfaecher). Leere Plaetze sind dort null.
        private static readonly HashSet<string> SlotLists = new HashSet<string>
        {
            nameof(CardShelfSaveData) + ".cardDataList",
            nameof(CardItemCombiShelfSaveData) + ".cardDataList",
        };

        // Listen mit einer parallelen Preisliste gleicher Laenge
        private static readonly Dictionary<string, string> ParallelLists = new Dictionary<string, string>
        {
            { "cardInBagList", "cardInBagPriceList" },
        };

        private static readonly JsonSerializer ItemSerializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            ContractResolver = new FieldsOnlyResolver(),
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
        });

        private static readonly Dictionary<Type, bool> CanContainCache = new Dictionary<Type, bool>();
        private static readonly Dictionary<Type, FieldInfo[]> FieldCache = new Dictionary<Type, FieldInfo[]>();
        private static readonly Assembly GameAssembly = typeof(CGameData).Assembly;

        private static int _saveDepth;
        private static List<Action> _undo;
        private static Sidecar _pending;
        private static int _pendingSlot;
        private static int? _loadSlot;
        private static readonly HashSet<int> RestoreFailed = new HashSet<int>();

        public static void Install(Harmony harmony)
        {
            var self = typeof(SaveGuard);
            harmony.Patch(AccessTools.Method(typeof(CSaveLoad), nameof(CSaveLoad.Save), new[] { typeof(int), typeof(bool) }),
                prefix: new HarmonyMethod(self, nameof(BeforeSave)),
                finalizer: new HarmonyMethod(self, nameof(AfterSave)));
            harmony.Patch(AccessTools.Method(typeof(CSaveLoad), nameof(CSaveLoad.Load), new[] { typeof(int) }),
                prefix: new HarmonyMethod(self, nameof(BeforeLoad)));
            harmony.Patch(AccessTools.Method(typeof(CSaveLoad), nameof(CSaveLoad.LoadBackup), new[] { typeof(int) }),
                prefix: new HarmonyMethod(self, nameof(BeforeLoad)));
            harmony.Patch(AccessTools.Method(typeof(CGameData), nameof(CGameData.PropagateLoadData), new[] { typeof(CGameData) }),
                prefix: new HarmonyMethod(self, nameof(BeforePropagate)),
                postfix: new HarmonyMethod(self, nameof(AfterPropagate)));
            Log.Info("Spielstand-Schutz aktiv (Mod-Karten werden separat gespeichert)");
        }

        private static bool Active => CardRegistry.Instance.MapEntries.Any();

        private static string SidecarDir => Path.Combine(Application.persistentDataPath, "ShopLoader");
        private static string SidecarPath(int slot) => Path.Combine(SidecarDir, $"slot{slot}.json");

        // ---------------------------------------------------------------- Speichern

        private static void BeforeSave(int saveSlotIndex)
        {
            if (_saveDepth++ > 0) return; // Spiel speichert bei Fehlern rekursiv neu
            _undo = null;
            _pending = null;
            try
            {
                if (!Active || UsesNativeSaves() || CGameData.instance == null) return;
                CardInjector.EnsureInjected();

                var sidecar = new Sidecar
                {
                    Version = FormatVersion,
                    Slot = saveSlotIndex,
                    Stamp = Stamp(CGameData.instance),
                    SavedAt = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
                };
                var undo = new List<Action>();

                // 1. Objekte im Spielstand (Regale, Decks, Kunden ...): erst alles finden, dann von hinten aendern
                var found = new List<Found>();
                Walk(CGameData.instance, "", 0, found);
                for (int i = found.Count - 1; i >= 0; i--) found[i].Apply(undo);
                sidecar.Objects = found.Select(f => f.Record).ToList();

                // 2. Indexbasierte Sammlungslisten
                sidecar.Collection = ScrubCollections(undo);

                _undo = undo;
                _pending = sidecar;
                _pendingSlot = saveSlotIndex;
            }
            catch (Exception ex)
            {
                Log.Error("Mod-Karten konnten nicht aus dem Spielstand geloest werden, Spielstand enthaelt sie diesmal direkt", ex);
                Undo();
                _pending = null;
            }
        }

        private static Exception AfterSave(Exception __exception)
        {
            if (--_saveDepth > 0) return __exception;
            try
            {
                if (_pending != null && __exception == null) WriteSidecar(_pendingSlot, _pending);
            }
            catch (Exception ex)
            {
                Log.Error($"Mod-Karten-Datei fuer Slot {_pendingSlot} konnte nicht geschrieben werden", ex);
            }
            finally
            {
                Undo();
                _pending = null;
            }
            return __exception;
        }

        private static void Undo()
        {
            if (_undo == null) return;
            for (int i = _undo.Count - 1; i >= 0; i--)
            {
                try { _undo[i](); }
                catch (Exception ex) { Log.Error("Wiederherstellen nach dem Speichern fehlgeschlagen", ex); }
            }
            _undo = null;
        }

        private static void WriteSidecar(int slot, Sidecar sidecar)
        {
            Directory.CreateDirectory(SidecarDir);
            string path = SidecarPath(slot);
            if (RestoreFailed.Contains(slot) && File.Exists(path))
            {
                // Laden hat diesmal nicht geklappt: alte Datei nicht ueberschreiben, sondern aufheben
                string keep = Path.Combine(SidecarDir, $"slot{slot}.nicht-geladen-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.json");
                File.Move(path, keep);
                Log.Warn($"Alte Mod-Karten-Datei aufgehoben als {Path.GetFileName(keep)}");
                RestoreFailed.Remove(slot);
            }
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(sidecar, Formatting.Indented));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            Log.Info($"Slot {slot}: {sidecar.Collection.Count} Sammlungseintraege und {sidecar.Objects.Count} Objekte von Mod-Karten separat gespeichert");
        }

        private static List<CollectionRecord> ScrubCollections(List<Action> undo)
        {
            var result = new List<CollectionRecord>();
            foreach (var entry in CardRegistry.Instance.MapEntries.OrderBy(e => e.GameId))
            {
                var set = ParseSet(entry.Set);
                var baseExp = CardInjector.ToExpansion(set);
                int pos = (Shown(baseExp) ?? EmptyList).IndexOf((EMonsterType)entry.GameId);
                if (pos < 0) continue;

                foreach (var (key, exp) in CollectionKeys)
                {
                    if (!SameShownList(exp, baseExp)) continue;
                    var lists = Lists.For(key);
                    if (lists == null) continue;
                    int per = CPlayerData.GetCardAmountPerMonsterType(exp);
                    for (int v = 0; v < per; v++)
                    {
                        int idx = pos * per + v;
                        var rec = lists.Take(idx, undo);
                        if (rec == null) continue;
                        rec.Card = entry.FullId;
                        rec.Key = key;
                        rec.Variant = v;
                        result.Add(rec);
                    }
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- Laden

        private static void BeforeLoad(int slotIndex) => _loadSlot = slotIndex;

        private static int CurrentLoadSlot()
        {
            if (_loadSlot.HasValue) return _loadSlot.Value;
            try { return CSingleton<CGameManager>.Instance.m_CurrentSaveLoadSlotSelectedIndex; } catch { return 0; }
        }

        private static Sidecar _loaded;

        private static void BeforePropagate(CGameData gameData)
        {
            _loaded = null;
            if (gameData == null || !gameData.m_IsMainGame || !Active || UsesNativeSaves()) return;
            int slot = CurrentLoadSlot();
            _loadSlot = null;
            try
            {
                string path = SidecarPath(slot);
                if (!File.Exists(path))
                {
                    Log.Info($"Slot {slot}: keine Mod-Karten-Datei (aelterer Spielstand oder keine Mod-Karten)");
                    return;
                }
                var sidecar = JsonConvert.DeserializeObject<Sidecar>(File.ReadAllText(path));
                if (sidecar == null || sidecar.Version > FormatVersion)
                {
                    Log.Error($"Slot {slot}: Mod-Karten-Datei hat ein unbekanntes Format, wird nicht geladen");
                    RestoreFailed.Add(slot);
                    return;
                }
                string stamp = Stamp(gameData);
                if (sidecar.Stamp != stamp)
                {
                    Log.Warn($"Slot {slot}: Mod-Karten-Datei passt nicht zu diesem Spielstand (Datei {sidecar.Stamp}, Spielstand {stamp}). " +
                             "Wird nicht geladen und beim naechsten Speichern aufgehoben.");
                    RestoreFailed.Add(slot);
                    return;
                }

                CardInjector.EnsureInjected();
                int ok = 0, skipped = 0;
                foreach (var rec in sidecar.Objects ?? new List<ObjectRecord>())
                {
                    if (RestoreObject(gameData, rec)) ok++;
                    else skipped++;
                }
                if (skipped > 0) Log.Warn($"Slot {slot}: {skipped} Objekte von Mod-Karten konnten nicht zurueckgelegt werden");
                Log.Info($"Slot {slot}: {ok} Objekte von Mod-Karten zurueckgelegt");
                _loaded = sidecar;
                RestoreFailed.Remove(slot);
            }
            catch (Exception ex)
            {
                Log.Error($"Slot {slot}: Mod-Karten konnten nicht geladen werden. Die Datei bleibt erhalten.", ex);
                RestoreFailed.Add(slot);
            }
        }

        private static void AfterPropagate()
        {
            var sidecar = _loaded;
            _loaded = null;
            if (sidecar?.Collection == null) return;
            try
            {
                var byId = CardRegistry.Instance.MapEntries.ToDictionary(e => e.FullId);
                int ok = 0, skipped = 0;
                foreach (var rec in sidecar.Collection)
                {
                    if (!byId.TryGetValue(rec.Card ?? "", out var entry)) { skipped++; continue; }
                    var baseExp = CardInjector.ToExpansion(ParseSet(entry.Set));
                    var exp = CollectionKeys.FirstOrDefault(k => k.Key == rec.Key).Exp;
                    if (!CollectionKeys.Any(k => k.Key == rec.Key) || !SameShownList(exp, baseExp)) { skipped++; continue; }
                    int pos = (Shown(baseExp) ?? EmptyList).IndexOf((EMonsterType)entry.GameId);
                    var lists = Lists.For(rec.Key);
                    int per = CPlayerData.GetCardAmountPerMonsterType(exp);
                    if (pos < 0 || lists == null || rec.Variant < 0 || rec.Variant >= per) { skipped++; continue; }
                    if (lists.Put(pos * per + rec.Variant, rec)) ok++;
                    else skipped++;
                }
                Log.Info($"Mod-Karten-Sammlung geladen: {ok} Eintraege" + (skipped > 0 ? $", {skipped} uebersprungen" : ""));
            }
            catch (Exception ex)
            {
                Log.Error("Mod-Karten-Sammlung konnte nicht geladen werden", ex);
                RestoreFailed.Add(sidecar.Slot);
            }
        }

        private static bool RestoreObject(CGameData root, ObjectRecord rec)
        {
            int gameId = GameIdOf(rec.Card);
            if (gameId < 0) return false;
            object target = Resolve(root, rec.Path);
            if (target == null) return false;

            if (rec.Kind == "field")
            {
                var field = FieldsOf(target.GetType()).FirstOrDefault(f => f.Name == rec.Field);
                if (field == null || field.FieldType != typeof(EMonsterType)) return false;
                field.SetValue(target, (EMonsterType)gameId);
                return true;
            }

            if ((rec.Kind == "remove" && target is IList list && !list.IsFixedSize) ||
                (rec.Kind == "null" && (list = target as IList) != null))
            {
                Type elem = ElementType(list.GetType());
                object item;
                if (elem == typeof(EMonsterType)) item = (EMonsterType)gameId;
                else if (elem == typeof(int)) item = gameId;
                else
                {
                    if (rec.Item == null || elem == null) return false;
                    item = rec.Item.ToObject(elem, ItemSerializer);
                    if (item is CardData cd) cd.monsterType = (EMonsterType)gameId;
                    else if (item is CompactCardDataAmount cc)
                    {
                        int pos = (Shown(cc.expansionType) ?? EmptyList).IndexOf((EMonsterType)gameId);
                        if (pos < 0) return false;
                        cc.cardSaveIndex = pos * CPlayerData.GetCardAmountPerMonsterType(cc.expansionType) + rec.Variant;
                    }
                }
                if (rec.Kind == "null")
                {
                    if (rec.Index < 0 || rec.Index >= list.Count || list[rec.Index] != null) return false;
                    list[rec.Index] = item;
                    return true;
                }
                int at = Math.Min(Math.Max(rec.Index, 0), list.Count);
                list.Insert(at, item);
                if (rec.Parallel != null)
                {
                    // Parallele Liste liegt neben der Liste im selben Objekt
                    int dot = rec.Path.LastIndexOf('.');
                    object owner = dot < 0 ? root : Resolve(root, rec.Path.Substring(0, dot));
                    var pf = owner == null ? null : FieldsOf(owner.GetType()).FirstOrDefault(f => f.Name == rec.Parallel);
                    if (pf?.GetValue(owner) is IList par && !par.IsFixedSize)
                    {
                        Type pe = ElementType(par.GetType());
                        object pv = rec.ParallelValue != null && pe != null ? rec.ParallelValue.ToObject(pe) : (pe != null && pe.IsValueType ? Activator.CreateInstance(pe) : null);
                        par.Insert(Math.Min(at, par.Count), pv);
                    }
                }
                return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- Objekt-Durchlauf

        private sealed class Found
        {
            public ObjectRecord Record;
            public object Container;
            public FieldInfo Field;
            public IList List;
            public object Item;
            public IList Parallel;

            public void Apply(List<Action> undo)
            {
                if (Record.Kind == "field")
                {
                    object old = Field.GetValue(Container);
                    Field.SetValue(Container, Fallback(Container));
                    var c = Container; var f = Field;
                    undo.Add(() => f.SetValue(c, old));
                }
                else
                {
                    int index = Record.Index;
                    var l = List; var item = Item;
                    if (index >= l.Count || !ReferenceEquals(l[index], item) && !Equals(l[index], item)) return;
                    if (Record.Kind == "null")
                    {
                        l[index] = null;
                        undo.Add(() => { if (index < l.Count) l[index] = item; });
                        return;
                    }
                    l.RemoveAt(index);
                    undo.Add(() => l.Insert(Math.Min(index, l.Count), item));
                    var par = Parallel;
                    if (par != null && index < par.Count)
                    {
                        object pv = par[index];
                        par.RemoveAt(index);
                        undo.Add(() => par.Insert(Math.Min(index, par.Count), pv));
                    }
                }
            }
        }

        private static void Walk(object obj, string path, int depth, List<Found> found)
        {
            if (obj == null || depth > 12) return;
            foreach (var field in FieldsOf(obj.GetType()))
            {
                if (!CanContainCard(field.FieldType) && !IntMonsterLists.Contains(field.Name)) continue;
                object value = field.GetValue(obj);
                string p = path.Length == 0 ? field.Name : path + "." + field.Name;

                if (field.FieldType == typeof(EMonsterType))
                {
                    int id = (int)(EMonsterType)value;
                    if (id >= CardRegistry.FirstGameId)
                    {
                        found.Add(new Found
                        {
                            Container = obj,
                            Field = field,
                            Record = new ObjectRecord { Kind = "field", Path = path, Field = field.Name, Card = FullIdOf(id) },
                        });
                    }
                }
                else if (value is IList list)
                {
                    WalkList(list, p, field.Name, obj, depth + 1, found);
                }
                else if (value != null && !field.FieldType.IsValueType)
                {
                    Walk(value, p, depth + 1, found);
                }
            }
        }

        private static void WalkList(IList list, string path, string fieldName, object owner, int depth, List<Found> found)
        {
            if (depth > 12) return;
            Type elem = ElementType(list.GetType());
            if (elem == null) return;
            bool intIds = elem == typeof(int) && IntMonsterLists.Contains(fieldName);
            if (!intIds && !CanContainCard(elem)) return;
            bool canRemove = !list.IsFixedSize;
            bool slots = owner != null && SlotLists.Contains(owner.GetType().Name + "." + fieldName);
            IList parallel = null;
            string parallelName = null;
            if (owner != null && ParallelLists.TryGetValue(fieldName, out parallelName))
                parallel = FieldsOf(owner.GetType()).FirstOrDefault(f => f.Name == parallelName)?.GetValue(owner) as IList;
            if (parallel == null) parallelName = null;

            for (int i = 0; i < list.Count; i++)
            {
                object item = list[i];
                if (item == null) continue;
                if ((canRemove || slots) && IsCustomItem(item, intIds, out int gameId, out int variant))
                {
                    found.Add(new Found
                    {
                        List = list,
                        Item = item,
                        Parallel = slots ? null : parallel,
                        Record = new ObjectRecord
                        {
                            Kind = slots ? "null" : "remove",
                            Parallel = slots ? null : parallelName,
                            ParallelValue = !slots && parallel != null && i < parallel.Count ? JToken.FromObject(parallel[i]) : null,
                            Path = path,
                            Index = i,
                            Card = FullIdOf(gameId),
                            Variant = variant,
                            Item = item is EMonsterType || item is int ? null : JToken.FromObject(item, ItemSerializer),
                        },
                    });
                    continue;
                }
                if (intIds || item is EMonsterType) continue;
                string p = path + "[" + i + "]";
                if (item is IList inner) WalkList(inner, p, fieldName, null, depth + 1, found);
                else if (!item.GetType().IsValueType) Walk(item, p, depth + 1, found);
            }
        }

        private static bool IsCustomItem(object item, bool intIds, out int gameId, out int variant)
        {
            gameId = -1;
            variant = 0;
            switch (item)
            {
                case EMonsterType m:
                    gameId = (int)m;
                    break;
                case int n when intIds:
                    gameId = n;
                    break;
                case CardData cd:
                    gameId = (int)cd.monsterType;
                    break;
                case CompactCardDataAmount cc:
                    int per = CPlayerData.GetCardAmountPerMonsterType(cc.expansionType);
                    var shown = Shown(cc.expansionType) ?? EmptyList;
                    int pos = per > 0 ? cc.cardSaveIndex / per : -1;
                    if (pos >= 0 && pos < shown.Count) gameId = (int)shown[pos];
                    variant = per > 0 ? cc.cardSaveIndex % per : 0;
                    break;
            }
            return gameId >= CardRegistry.FirstGameId;
        }

        private static object Fallback(object container)
        {
            var exp = ECardExpansionType.Tetramon;
            var f = FieldsOf(container.GetType()).FirstOrDefault(x => x.FieldType == typeof(ECardExpansionType));
            if (f != null) exp = (ECardExpansionType)f.GetValue(container);
            var shown = Shown(exp) ?? EmptyList;
            return shown.Count > 0 ? shown[0] : EMonsterType.None;
        }

        private static object Resolve(object root, string path)
        {
            object cur = root;
            if (string.IsNullOrEmpty(path)) return cur;
            int i = 0;
            while (i < path.Length && cur != null)
            {
                if (path[i] == '.') { i++; continue; }
                if (path[i] == '[')
                {
                    int end = path.IndexOf(']', i);
                    if (end < 0 || !(cur is IList list)) return null;
                    int idx = int.Parse(path.Substring(i + 1, end - i - 1), CultureInfo.InvariantCulture);
                    if (idx < 0 || idx >= list.Count) return null;
                    cur = list[idx];
                    i = end + 1;
                    continue;
                }
                int next = path.IndexOfAny(new[] { '.', '[' }, i);
                if (next < 0) next = path.Length;
                string name = path.Substring(i, next - i);
                var field = FieldsOf(cur.GetType()).FirstOrDefault(f => f.Name == name);
                if (field == null) return null;
                cur = field.GetValue(cur);
                i = next;
            }
            return cur;
        }

        private static FieldInfo[] FieldsOf(Type t)
        {
            if (FieldCache.TryGetValue(t, out var cached)) return cached;
            var fields = new List<FieldInfo>();
            for (var cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                fields.AddRange(cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(f => !f.IsNotSerialized && !f.IsInitOnly));
            }
            var result = fields.OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
            FieldCache[t] = result;
            return result;
        }

        private static Type ElementType(Type listType)
        {
            if (listType.IsArray) return listType.GetElementType();
            for (var t = listType; t != null; t = t.BaseType)
            {
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) return t.GetGenericArguments()[0];
            }
            return null;
        }

        private static bool CanContainCard(Type t)
        {
            if (t == typeof(EMonsterType) || t == typeof(CardData) || t == typeof(CompactCardDataAmount)) return true;
            if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime)) return false;
            if (CanContainCache.TryGetValue(t, out bool cached)) return cached;
            CanContainCache[t] = false; // Schutz gegen Zyklen

            bool result;
            Type elem = typeof(IList).IsAssignableFrom(t) ? ElementType(t) : null;
            if (elem != null) result = CanContainCard(elem);
            else if (t.Assembly != GameAssembly || typeof(UnityEngine.Object).IsAssignableFrom(t) || !t.IsSerializable || t.IsValueType) result = false;
            else result = FieldsOf(t).Any(f => CanContainCard(f.FieldType));
            CanContainCache[t] = result;
            return result;
        }

        // ---------------------------------------------------------------- Sammlungslisten

        private sealed class Lists
        {
            public List<int> Collected;
            public List<bool> IsCollected;
            public List<float> PriceSet;
            public List<MarketPrice> Market;
            public List<FloatList> Graded;

            public static Lists For(string key)
            {
                var t = typeof(CPlayerData);
                T Get<T>(string name) where T : class =>
                    t.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) as T;
                var l = new Lists
                {
                    Collected = Get<List<int>>("m_CardCollectedList" + key),
                    IsCollected = Get<List<bool>>("m_IsCardCollectedList" + key),
                    PriceSet = Get<List<float>>("m_CardPriceSetList" + key),
                    Market = Get<List<MarketPrice>>("m_GenCardMarketPriceList" + key),
                    Graded = Get<List<FloatList>>("m_GradedCardPriceSetList" + key),
                };
                return l.Collected == null ? null : l;
            }

            /// <summary>Werte an idx merken, im Spielzustand auf Standard setzen. Null, wenn nichts zu merken ist.</summary>
            public CollectionRecord Take(int idx, List<Action> undo)
            {
                var rec = new CollectionRecord();
                bool any = false;
                if (idx < Collected.Count)
                {
                    int v = Collected[idx];
                    rec.Amount = v; any |= v != 0;
                    var l = Collected; l[idx] = 0; undo.Add(() => l[idx] = v);
                }
                if (IsCollected != null && idx < IsCollected.Count)
                {
                    bool v = IsCollected[idx];
                    rec.IsCollected = v; any |= v;
                    var l = IsCollected; l[idx] = false; undo.Add(() => l[idx] = v);
                }
                if (PriceSet != null && idx < PriceSet.Count)
                {
                    float v = PriceSet[idx];
                    rec.PriceSet = v; any |= v != 0f;
                    var l = PriceSet; l[idx] = 0f; undo.Add(() => l[idx] = v);
                }
                if (Market != null && idx < Market.Count && Market[idx] != null)
                {
                    var v = Market[idx];
                    rec.MarketPrice = v.generatedMarketPrice;
                    rec.MarketChange = v.pricePercentChangeList;
                    rec.MarketHistory = v.pastPricePercentChangeList != null ? new List<float>(v.pastPricePercentChangeList) : null;
                    any |= v.generatedMarketPrice != 0f;
                    var l = Market;
                    l[idx] = new MarketPrice { pastPricePercentChangeList = new List<float>() };
                    undo.Add(() => l[idx] = v);
                }
                if (Graded != null && idx < Graded.Count && Graded[idx]?.floatDataList != null)
                {
                    var g = Graded[idx].floatDataList;
                    var old = new List<float>(g);
                    rec.GradedPrices = old;
                    any |= old.Any(x => x != 0f);
                    for (int i = 0; i < g.Count; i++) g[i] = 0f;
                    undo.Add(() => { for (int i = 0; i < g.Count && i < old.Count; i++) g[i] = old[i]; });
                }
                return any ? rec : null;
            }

            public bool Put(int idx, CollectionRecord rec)
            {
                if (idx >= Collected.Count) return false;
                Collected[idx] = rec.Amount;
                if (IsCollected != null && idx < IsCollected.Count) IsCollected[idx] = rec.IsCollected;
                if (PriceSet != null && idx < PriceSet.Count) PriceSet[idx] = rec.PriceSet;
                if (Market != null && idx < Market.Count && (rec.MarketPrice != 0f || rec.MarketHistory != null))
                {
                    Market[idx] = new MarketPrice
                    {
                        generatedMarketPrice = rec.MarketPrice,
                        pricePercentChangeList = rec.MarketChange,
                        pastPricePercentChangeList = rec.MarketHistory ?? new List<float>(),
                    };
                }
                if (Graded != null && idx < Graded.Count && rec.GradedPrices != null)
                {
                    if (Graded[idx] == null) Graded[idx] = new FloatList();
                    if (Graded[idx].floatDataList == null) Graded[idx].floatDataList = new List<float>();
                    var g = Graded[idx].floatDataList;
                    for (int i = 0; i < rec.GradedPrices.Count; i++)
                    {
                        if (i < g.Count) g[i] = rec.GradedPrices[i];
                        else g.Add(rec.GradedPrices[i]);
                    }
                }
                return true;
            }
        }

        // ---------------------------------------------------------------- Hilfen

        private static bool SameShownList(ECardExpansionType a, ECardExpansionType b)
        {
            var la = Shown(a);
            return la != null && ReferenceEquals(la, Shown(b));
        }

        private static readonly HashSet<ECardExpansionType> BrokenSets = new HashSet<ECardExpansionType>();
        private static readonly List<EMonsterType> EmptyList = new List<EMonsterType>();

        /// <summary>
        /// InventoryBase.GetShownMonsterList, aber robust: Andere Mods (z. B. BepInEx-Mods mit eigenen Sets) koennen
        /// den Aufruf fuer einzelne Sets abstuerzen lassen. Solche Sets werden dann einfach uebersprungen.
        /// </summary>
        private static List<EMonsterType> Shown(ECardExpansionType exp)
        {
            try
            {
                return InventoryBase.GetShownMonsterList(exp);
            }
            catch (Exception ex)
            {
                if (BrokenSets.Add(exp)) Log.Warn($"Monsterliste fuer Set {exp} nicht lesbar ({ex.GetType().Name}), Set wird beim Spielstand-Schutz uebersprungen");
                return null;
            }
        }

        private static ShopLoader.Content.CardSet ParseSet(string set) =>
            Enum.TryParse(set, out ShopLoader.Content.CardSet s) ? s : ShopLoader.Content.CardSet.Tetramon;

        private static string FullIdOf(int gameId) =>
            CardRegistry.Instance.MapEntries.FirstOrDefault(e => e.GameId == gameId)?.FullId ?? "unbekannt:" + gameId;

        private static int GameIdOf(string fullId)
        {
            if (string.IsNullOrEmpty(fullId)) return -1;
            var entry = CardRegistry.Instance.MapEntries.FirstOrDefault(e => e.FullId == fullId);
            if (entry != null) return entry.GameId;
            // "unbekannt:123456" aus einem Spielstand ohne Eintrag in der ID-Liste
            if (fullId.StartsWith("unbekannt:", StringComparison.Ordinal) &&
                int.TryParse(fullId.Substring(10), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) return id;
            return -1;
        }

        private static string Stamp(CGameData g) =>
            g.m_SaveCycle.ToString(CultureInfo.InvariantCulture) + "/" + g.m_SaveIndex.ToString(CultureInfo.InvariantCulture);

        private static bool UsesNativeSaves()
        {
            try { return GA.PlatformManager.Instance != null && GA.PlatformManager.Instance.UseNativeSaves(); }
            catch { return false; }
        }

        private sealed class FieldsOnlyResolver : DefaultContractResolver
        {
            protected override List<MemberInfo> GetSerializableMembers(Type objectType) =>
                objectType.GetFields(BindingFlags.Instance | BindingFlags.Public)
                    .Where(f => !f.IsNotSerialized).Cast<MemberInfo>().ToList();

            protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
            {
                var p = base.CreateProperty(member, memberSerialization);
                p.Readable = true;
                p.Writable = true;
                return p;
            }
        }

        // ---------------------------------------------------------------- Dateiformat

        private sealed class Sidecar
        {
            [JsonProperty("version")] public int Version;
            [JsonProperty("slot")] public int Slot;
            [JsonProperty("stamp")] public string Stamp;
            [JsonProperty("savedAt")] public string SavedAt;
            [JsonProperty("collection")] public List<CollectionRecord> Collection = new List<CollectionRecord>();
            [JsonProperty("objects")] public List<ObjectRecord> Objects = new List<ObjectRecord>();
        }

        private sealed class CollectionRecord
        {
            [JsonProperty("card")] public string Card;
            [JsonProperty("list")] public string Key;
            [JsonProperty("variant")] public int Variant;
            [JsonProperty("amount")] public int Amount;
            [JsonProperty("collected")] public bool IsCollected;
            [JsonProperty("priceSet")] public float PriceSet;
            [JsonProperty("marketPrice")] public float MarketPrice;
            [JsonProperty("marketChange")] public float MarketChange;
            [JsonProperty("marketHistory", NullValueHandling = NullValueHandling.Ignore)] public List<float> MarketHistory;
            [JsonProperty("gradedPrices", NullValueHandling = NullValueHandling.Ignore)] public List<float> GradedPrices;
        }

        private sealed class ObjectRecord
        {
            [JsonProperty("kind")] public string Kind;
            [JsonProperty("path")] public string Path;
            [JsonProperty("index", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Index;
            [JsonProperty("field", NullValueHandling = NullValueHandling.Ignore)] public string Field;
            [JsonProperty("card")] public string Card;
            [JsonProperty("variant", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Variant;
            [JsonProperty("item", NullValueHandling = NullValueHandling.Ignore)] public JToken Item;
            [JsonProperty("parallel", NullValueHandling = NullValueHandling.Ignore)] public string Parallel;
            [JsonProperty("parallelValue", NullValueHandling = NullValueHandling.Ignore)] public JToken ParallelValue;
        }
    }
}
