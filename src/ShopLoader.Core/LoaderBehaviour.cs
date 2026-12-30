using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ShopLoader.Core
{
    /// <summary>
    /// Unsichtbares GameObject, das Mods jeden Frame aufruft und das Mod-Menue zeigt.
    /// F8 blendet das Menue ein und aus.
    /// </summary>
    internal sealed class LoaderBehaviour : MonoBehaviour
    {
        private const float BannerSeconds = 8f;
        private float _bannerUntil;
        private bool _show;
        private Vector2 _scroll;
        private Rect _window = new Rect(20, 20, 520, 440);
        private LoadedMod _selected;
        private readonly Dictionary<ConfigEntryBase, string> _textBuffers = new Dictionary<ConfigEntryBase, string>();

        private void Start()
        {
            _bannerUntil = Time.realtimeSinceStartup + BannerSeconds;
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F8))
            {
                _show = !_show;
            }
            ModManager.Broadcast("OnUpdate", m => m.OnUpdate());
        }

        private void OnGUI()
        {
            if (Time.realtimeSinceStartup < _bannerUntil)
            {
                int loaded = ModManager.Mods.Count(m => m.Info.State == ModState.Loaded);
                int failed = ModManager.Mods.Count(m => m.Info.State == ModState.Failed);
                string text = $"TheosModLoader {ShopLoaderApi.LoaderVersion.ToString(3)}: {loaded} Mods geladen" +
                              (failed > 0 ? $", {failed} mit Fehler" : "") + "  (F8 = Mod-Menue)";
                GUI.Box(new Rect(10, Screen.height - 40, 520, 30), text);
            }

            if (_show)
            {
                _window = GUI.Window(0x5150, _window, DrawWindow, _selected == null ? "TheosModLoader: Mods" : "Einstellungen: " + _selected.Info.Name);
            }

            ModManager.Broadcast("OnGUI", m => m.OnGUI());
        }

        private void DrawWindow(int id)
        {
            _scroll = GUILayout.BeginScrollView(_scroll);
            if (_selected == null) DrawModList();
            else DrawConfig(_selected);
            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0, 0, 10000, 20));
        }

        private string _testMessage;

        private void DrawModList()
        {
            if (ShopLoaderApi.Cards.Count > 0)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button($"Test: {ShopLoaderApi.Cards.Count} eigene Karten ins Sammelalbum legen", GUILayout.Width(330)))
                {
                    _testMessage = GiveCards();
                }
                GUILayout.EndHorizontal();
                if (_testMessage != null) GUILayout.Label(_testMessage);
                GUILayout.Space(8);
            }

            if (ModManager.Mods.Count == 0)
            {
                GUILayout.Label("Keine Mods gefunden. Lege sie in den Ordner \"Mods\" im Spielordner.");
            }
            foreach (var mod in ModManager.Mods)
            {
                var info = mod.Info;
                GUILayout.BeginHorizontal();
                GUILayout.Label($"<b>{info.Name}</b> {info.Version.ToString(3)}  [{StateText(info.State)}]");
                GUILayout.FlexibleSpace();
                if (mod.Instance != null && mod.Instance.Context.HasConfig && GUILayout.Button("Einstellungen", GUILayout.Width(110)))
                {
                    _selected = mod;
                    _textBuffers.Clear();
                    _scroll = Vector2.zero;
                }
                GUILayout.EndHorizontal();
                if (!string.IsNullOrEmpty(info.Error))
                {
                    GUILayout.Label("   Fehler: " + info.Error);
                }
            }
        }

        private void DrawConfig(LoadedMod mod)
        {
            var config = mod.Instance.Context.Config;
            foreach (var entry in config.Entries)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(entry.Key, GUILayout.Width(200));
                try
                {
                    DrawEditor(entry);
                }
                catch (Exception ex)
                {
                    GUILayout.Label("Fehler: " + ex.Message);
                }
                if (GUILayout.Button("Standard", GUILayout.Width(70)))
                {
                    entry.ResetToDefault();
                    _textBuffers.Remove(entry);
                }
                GUILayout.EndHorizontal();
                if (!string.IsNullOrEmpty(entry.Description))
                {
                    GUILayout.Label("   " + entry.Description);
                }
            }

            GUILayout.Space(10);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Zurueck")) _selected = null;
            if (GUILayout.Button("Datei neu laden"))
            {
                config.Reload();
                _textBuffers.Clear();
            }
            GUILayout.EndHorizontal();
        }

        private void DrawEditor(ConfigEntryBase entry)
        {
            Type t = entry.ValueType;
            if (t == typeof(bool))
            {
                bool v = (bool)entry.BoxedValue;
                bool nv = GUILayout.Toggle(v, v ? "An" : "Aus");
                if (nv != v) entry.BoxedValue = nv;
            }
            else if (t.IsEnum)
            {
                if (GUILayout.Button(entry.BoxedValue.ToString()))
                {
                    var values = Enum.GetValues(t);
                    int i = Array.IndexOf(values, entry.BoxedValue);
                    entry.BoxedValue = values.GetValue((i + 1) % values.Length);
                }
            }
            else if ((t == typeof(float) || t == typeof(double) || t == typeof(int)) && entry.Min != null)
            {
                float min = Convert.ToSingle(entry.Min), max = Convert.ToSingle(entry.Max);
                float v = Convert.ToSingle(entry.BoxedValue);
                float nv = GUILayout.HorizontalSlider(v, min, max, GUILayout.Width(140));
                GUILayout.Label(t == typeof(int) ? ((int)Math.Round(nv)).ToString() : nv.ToString("0.##", CultureInfo.InvariantCulture), GUILayout.Width(50));
                if (Math.Abs(nv - v) > 0.0001f)
                {
                    entry.BoxedValue = t == typeof(int) ? (object)(int)Math.Round(nv) : nv;
                }
            }
            else
            {
                if (!_textBuffers.TryGetValue(entry, out string buffer))
                {
                    buffer = Convert.ToString(entry.BoxedValue, CultureInfo.InvariantCulture);
                }
                string nb = GUILayout.TextField(buffer ?? "", GUILayout.Width(200));
                _textBuffers[entry] = nb;
                if (nb != buffer)
                {
                    try
                    {
                        entry.BoxedValue = t == typeof(string) ? nb : Convert.ChangeType(nb, t, CultureInfo.InvariantCulture);
                    }
                    catch
                    {
                        // ungueltige Eingabe, Puffer behalten bis sie gueltig ist
                    }
                }
            }
        }

        private static string GiveCards()
        {
            try
            {
                int n = Content.CardInjector.GiveAllToPlayer();
                return $"{n} Karten ins Sammelalbum gelegt. Im Laden das Album (Tetramon) oeffnen.";
            }
            catch (Exception ex)
            {
                Logger.For("Cards").Error("Testkarten fehlgeschlagen", ex);
                return "Fehler, siehe Log. Bist du im Laden (nicht im Titelmenue)?";
            }
        }

        private static string StateText(ModState s)
        {
            switch (s)
            {
                case ModState.Loaded: return "aktiv";
                case ModState.Failed: return "Fehler";
                case ModState.Disabled: return "aus";
                default: return s.ToString();
            }
        }

        private void OnApplicationQuit()
        {
            ModManager.Broadcast("OnQuit", m => m.OnQuit());
        }
    }
}
