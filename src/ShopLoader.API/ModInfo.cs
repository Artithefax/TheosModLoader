using System;
using System.Collections.Generic;

namespace ShopLoader
{
    public enum ModState
    {
        Discovered,
        Loaded,
        Failed,
        Disabled
    }

    /// <summary>Metadaten eines Mods, gelesen aus mod.json.</summary>
    public sealed class ModInfo
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public Version Version { get; internal set; }
        public IReadOnlyList<string> Authors { get; internal set; } = Array.Empty<string>();
        public string Description { get; internal set; }
        public string Directory { get; internal set; }
        public ModState State { get; internal set; }

        /// <summary>Fehlermeldung, falls State == Failed.</summary>
        public string Error { get; internal set; }

        public override string ToString() => $"{Name} ({Id}) v{Version}";
    }
}
