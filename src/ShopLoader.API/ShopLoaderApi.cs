using System;
using System.Collections.Generic;
using System.Linq;

namespace ShopLoader
{
    /// <summary>Globale Infos ueber den Loader und die geladenen Mods.</summary>
    public static class ShopLoaderApi
    {
        public static readonly Version LoaderVersion = typeof(ShopLoaderApi).Assembly.GetName().Version;

        private static IReadOnlyList<ModInfo> _mods = Array.Empty<ModInfo>();

        /// <summary>Alle gefundenen Mods, auch fehlgeschlagene oder deaktivierte.</summary>
        public static IReadOnlyList<ModInfo> Mods => _mods;

        public static bool IsLoaded(string modId) =>
            _mods.Any(m => m.State == ModState.Loaded && string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));

        /// <summary>Alle eigenen Karten aller Mods.</summary>
        public static IReadOnlyList<Content.CardDefinition> Cards => CardRegistry?.All ?? (IReadOnlyList<Content.CardDefinition>)Array.Empty<Content.CardDefinition>();

        internal static Content.ICardRegistry CardRegistry { get; set; }

        // Wird vom Loader-Kern gesetzt.
        internal static void SetMods(IReadOnlyList<ModInfo> mods) => _mods = mods;
    }
}
