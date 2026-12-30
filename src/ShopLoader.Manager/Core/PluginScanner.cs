using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace ShopLoader.Manager.Core
{
    /// <summary>Ein BepInEx-Plugin in einer DLL: [BepInPlugin(guid, name, version)] und seine Abhängigkeiten.</summary>
    public sealed class PluginInfo
    {
        public string Guid { get; init; }
        public string Name { get; init; }
        public string Version { get; init; }
        public string Dll { get; init; }
        /// <summary>Harte Abhängigkeiten (ohne sie lädt BepInEx das Plugin nicht).</summary>
        public List<string> Requires { get; } = new List<string>();
        /// <summary>Weiche Abhängigkeiten (wird genutzt, wenn vorhanden).</summary>
        public List<string> Optional { get; } = new List<string>();
        public List<string> Incompatible { get; } = new List<string>();
    }

    /// <summary>
    /// Liest BepInEx-Attribute aus DLLs, ohne sie zu laden (System.Reflection.Metadata).
    /// Ergebnisse werden pro Datei und Änderungszeit zwischengespeichert.
    /// </summary>
    public static class PluginScanner
    {
        private static readonly ConcurrentDictionary<string, (DateTime Stamp, List<PluginInfo> Plugins)> Cache =
            new ConcurrentDictionary<string, (DateTime, List<PluginInfo>)>(StringComparer.OrdinalIgnoreCase);

        public static List<PluginInfo> Scan(string dll)
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(dll);
                if (Cache.TryGetValue(dll, out var c) && c.Stamp == stamp) return c.Plugins;
                var list = Read(dll);
                Cache[dll] = (stamp, list);
                return list;
            }
            catch
            {
                return new List<PluginInfo>();
            }
        }

        private static List<PluginInfo> Read(string dll)
        {
            var result = new List<PluginInfo>();
            using var fs = File.OpenRead(dll);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return result;
            var md = pe.GetMetadataReader();
            var provider = new NameProvider();
            foreach (var th in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(th);
                PluginInfo info = null;
                var deps = new List<(string Kind, string Guid, int Flags)>();
                foreach (var ah in type.GetCustomAttributes())
                {
                    var attr = md.GetCustomAttribute(ah);
                    string attrName = AttributeName(md, attr);
                    if (attrName == null || !(attrName == "BepInPlugin" || attrName == "BepInDependency" || attrName == "BepInIncompatibility")) continue;
                    CustomAttributeValue<string> value;
                    try { value = attr.DecodeValue(provider); }
                    catch { continue; }
                    var args = value.FixedArguments;
                    if (attrName == "BepInPlugin" && args.Length >= 3)
                        info = new PluginInfo { Guid = args[0].Value as string, Name = args[1].Value as string, Version = args[2].Value as string, Dll = dll };
                    else if (attrName == "BepInDependency" && args.Length >= 1)
                    {
                        int flags = 1; // HardDependency ist Standard
                        if (args.Length >= 2 && args[1].Value is int i) flags = i;
                        deps.Add(("dep", args[0].Value as string, flags));
                    }
                    else if (attrName == "BepInIncompatibility" && args.Length >= 1)
                        deps.Add(("inc", args[0].Value as string, 0));
                }
                if (info?.Guid == null) continue;
                foreach (var d in deps)
                {
                    if (string.IsNullOrEmpty(d.Guid)) continue;
                    if (d.Kind == "inc") info.Incompatible.Add(d.Guid);
                    else if ((d.Flags & 1) != 0) info.Requires.Add(d.Guid);
                    else info.Optional.Add(d.Guid);
                }
                result.Add(info);
            }
            return result;
        }

        private static string AttributeName(MetadataReader md, CustomAttribute attr)
        {
            EntityHandle parent;
            if (attr.Constructor.Kind == HandleKind.MemberReference)
                parent = md.GetMemberReference((MemberReferenceHandle)attr.Constructor).Parent;
            else if (attr.Constructor.Kind == HandleKind.MethodDefinition)
                parent = md.GetMethodDefinition((MethodDefinitionHandle)attr.Constructor).GetDeclaringType();
            else return null;
            string name = parent.Kind switch
            {
                HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name),
                HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
                _ => null,
            };
            return name != null && name.EndsWith("Attribute", StringComparison.Ordinal) ? name.Substring(0, name.Length - 9) : name;
        }

        /// <summary>Minimaler Typ-Provider: Enums (z. B. DependencyFlags) werden als int gelesen.</summary>
        private sealed class NameProvider : ICustomAttributeTypeProvider<string>
        {
            public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
            public string GetSystemType() => "System.Type";
            public string GetSZArrayType(string elementType) => elementType + "[]";
            public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeDefinition(handle).Name);
            public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeReference(handle).Name);
            public string GetTypeFromSerializedName(string name) => name;
            public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
            public bool IsSystemType(string type) => type == "System.Type" || type == "Type";
        }
    }
}
