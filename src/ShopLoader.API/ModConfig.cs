using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ShopLoader
{
    /// <summary>
    /// Einstellungen eines Mods. Gespeichert in ShopLoader/config/&lt;mod-id&gt;/config.json
    /// und im Spiel ueber F8 &gt; Einstellungen aenderbar.
    /// </summary>
    /// <example>
    /// var speed = Context.Config.Bind("Geschwindigkeit", 1.5f, "Faktor fuer die Kassengeschwindigkeit", 0.5f, 5f);
    /// float f = speed.Value;
    /// </example>
    public sealed class ModConfig
    {
        private readonly string _path;
        private readonly List<ConfigEntryBase> _entries = new List<ConfigEntryBase>();
        private readonly Dictionary<string, ConfigEntryBase> _byKey = new Dictionary<string, ConfigEntryBase>(StringComparer.OrdinalIgnoreCase);
        private JObject _stored;
        private readonly ILog _log;

        internal ModConfig(string path, ILog log)
        {
            _path = path;
            _log = log;
            _stored = LoadFile();
        }

        public string FilePath => _path;
        public IReadOnlyList<ConfigEntryBase> Entries => _entries;

        /// <summary>Wird ausgeloest, wenn sich irgendeine Einstellung aendert.</summary>
        public event Action<ConfigEntryBase> Changed;

        /// <summary>Legt eine Einstellung an oder liest den gespeicherten Wert.</summary>
        public ConfigEntry<T> Bind<T>(string key, T defaultValue, string description = null)
            => BindInternal(key, defaultValue, description, null, null);

        /// <summary>Zahl mit erlaubtem Bereich (int, float, double).</summary>
        public ConfigEntry<T> Bind<T>(string key, T defaultValue, string description, T min, T max) where T : IComparable<T>
            => BindInternal(key, defaultValue, description, min, max);

        private ConfigEntry<T> BindInternal<T>(string key, T defaultValue, string description, object min, object max)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("key darf nicht leer sein");
            if (_byKey.TryGetValue(key, out var existing))
            {
                if (existing is ConfigEntry<T> same) return same;
                throw new InvalidOperationException($"Einstellung \"{key}\" existiert schon mit Typ {existing.ValueType.Name}");
            }

            var entry = new ConfigEntry<T>(this, key, defaultValue, description, min, max);
            if (_stored.TryGetValue(key, StringComparison.OrdinalIgnoreCase, out JToken token))
            {
                try
                {
                    entry.SetSilently(token.ToObject<T>());
                }
                catch (Exception ex)
                {
                    _log.Warn($"Einstellung {key} ungueltig, nehme Standardwert: {ex.Message}");
                }
            }
            _entries.Add(entry);
            _byKey[key] = entry;
            Save();
            return entry;
        }

        internal void OnEntryChanged(ConfigEntryBase entry)
        {
            Save();
            try
            {
                Changed?.Invoke(entry);
            }
            catch (Exception ex)
            {
                _log.Error("Fehler in Config.Changed", ex);
            }
        }

        /// <summary>Schreibt alle Werte in die Datei. Unbekannte Schluessel aus der Datei bleiben erhalten.</summary>
        public void Save()
        {
            try
            {
                foreach (var e in _entries)
                {
                    object v = e.BoxedValue;
                    _stored[e.Key] = v == null ? JValue.CreateNull() : v is Enum ? new JValue(v.ToString()) : JToken.FromObject(v);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                File.WriteAllText(_path, _stored.ToString(Formatting.Indented));
            }
            catch (Exception ex)
            {
                _log.Error("Einstellungen konnten nicht gespeichert werden", ex);
            }
        }

        /// <summary>Liest die Datei neu ein, z. B. nachdem sie von Hand bearbeitet wurde.</summary>
        public void Reload()
        {
            _stored = LoadFile();
            foreach (var e in _entries)
            {
                if (_stored.TryGetValue(e.Key, StringComparison.OrdinalIgnoreCase, out JToken token))
                {
                    try { e.BoxedValue = token.ToObject(e.ValueType); } catch { /* alten Wert behalten */ }
                }
            }
        }

        private JObject LoadFile()
        {
            try
            {
                if (File.Exists(_path)) return JObject.Parse(File.ReadAllText(_path));
            }
            catch (Exception ex)
            {
                _log.Warn($"config.json defekt, starte mit Standardwerten: {ex.Message}");
            }
            return new JObject();
        }
    }

    public abstract class ConfigEntryBase
    {
        protected ConfigEntryBase(string key, string description, object min, object max)
        {
            Key = key;
            Description = description;
            Min = min;
            Max = max;
        }

        public string Key { get; }
        public string Description { get; }
        public object Min { get; }
        public object Max { get; }
        public abstract Type ValueType { get; }
        public abstract object DefaultBoxed { get; }

        /// <summary>Wert als object, fuer Oberflaechen. Setzen loest Speichern und Changed aus.</summary>
        public abstract object BoxedValue { get; set; }

        public void ResetToDefault() => BoxedValue = DefaultBoxed;
    }

    public sealed class ConfigEntry<T> : ConfigEntryBase
    {
        private readonly ModConfig _owner;
        private T _value;

        internal ConfigEntry(ModConfig owner, string key, T defaultValue, string description, object min, object max)
            : base(key, description, min, max)
        {
            _owner = owner;
            DefaultValue = defaultValue;
            _value = defaultValue;
        }

        public T DefaultValue { get; }

        /// <summary>Wird ausgeloest, wenn sich der Wert aendert.</summary>
        public event Action<T> Changed;

        public T Value
        {
            get => _value;
            set
            {
                T clamped = Clamp(value);
                if (EqualityComparer<T>.Default.Equals(_value, clamped)) return;
                _value = clamped;
                try { Changed?.Invoke(_value); } catch { /* Fehler im Handler eines Mods nicht weiterreichen */ }
                _owner.OnEntryChanged(this);
            }
        }

        public override Type ValueType => typeof(T);
        public override object DefaultBoxed => DefaultValue;

        public override object BoxedValue
        {
            get => _value;
            set
            {
                object v = value;
                if (typeof(T).IsEnum)
                    v = v is string s ? Enum.Parse(typeof(T), s, true) : Enum.ToObject(typeof(T), v);
                else if (!(v is T))
                    v = Convert.ChangeType(v, typeof(T), CultureInfo.InvariantCulture);
                Value = (T)v;
            }
        }

        internal void SetSilently(T value) => _value = Clamp(value);

        private T Clamp(T value)
        {
            if (Min is IComparable<T> && value is IComparable<T> c)
            {
                if (c.CompareTo((T)Min) < 0) return (T)Min;
                if (c.CompareTo((T)Max) > 0) return (T)Max;
            }
            return value;
        }

        public static implicit operator T(ConfigEntry<T> entry) => entry.Value;
    }
}
