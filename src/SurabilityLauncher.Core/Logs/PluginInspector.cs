using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Logs;

public sealed record PluginInfo(string Guid, string Name, string Version);

/// <summary>Reads <c>[BepInPlugin(guid, name, version)]</c> from plugin dlls without loading them.</summary>
public static class PluginInspector
{
    public static IReadOnlyList<PluginInfo> ReadPlugins(string dllPath)
    {
        var result = new List<PluginInfo>();
        try
        {
            using var fs = File.OpenRead(dllPath);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return result;
            var md = pe.GetMetadataReader();
            foreach (var handle in md.CustomAttributes)
            {
                var attr = md.GetCustomAttribute(handle);
                if (!IsBepInPlugin(md, attr)) continue;
                var value = attr.DecodeValue(new StringOnlyTypeProvider());
                if (value.FixedArguments.Length >= 3 &&
                    value.FixedArguments[0].Value is string guid &&
                    value.FixedArguments[1].Value is string name &&
                    value.FixedArguments[2].Value is string ver)
                    result.Add(new PluginInfo(guid, name, ver));
            }
        }
        catch (BadImageFormatException) { }
        catch (IOException) { }
        catch (InvalidOperationException) { }
        return result;
    }

    /// <summary>All BepInPlugin GUIDs in a mod's folders (including disabled <c>.dll.old</c> files).</summary>
    public static IReadOnlyCollection<string> GuidsForMod(Profile profile, ModEntry mod)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in mod.Folders)
        {
            var dir = profile.Full(folder);
            if (!Directory.Exists(dir)) continue;
            foreach (var dll in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll.old", StringComparison.OrdinalIgnoreCase)))
                foreach (var p in ReadPlugins(dll))
                    set.Add(p.Guid);
        }
        return set;
    }

    private static bool IsBepInPlugin(MetadataReader md, CustomAttribute attr)
    {
        StringHandle nameHandle;
        if (attr.Constructor.Kind == HandleKind.MemberReference)
        {
            var mr = md.GetMemberReference((MemberReferenceHandle)attr.Constructor);
            if (mr.Parent.Kind != HandleKind.TypeReference) return false;
            nameHandle = md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name;
        }
        else if (attr.Constructor.Kind == HandleKind.MethodDefinition)
        {
            var mdef = md.GetMethodDefinition((MethodDefinitionHandle)attr.Constructor);
            nameHandle = md.GetTypeDefinition(mdef.GetDeclaringType()).Name;
        }
        else return false;
        return md.StringComparer.Equals(nameHandle, "BepInPlugin");
    }

    /// <summary>Decodes only primitive/string attribute arguments; enough for BepInPlugin's three strings.</summary>
    private sealed class StringOnlyTypeProvider : ICustomAttributeTypeProvider<object?>
    {
        public object? GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode;
        public object? GetSystemType() => typeof(Type);
        public object? GetSZArrayType(object? elementType) => null;
        public object? GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => null;
        public object? GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => null;
        public object? GetTypeFromSerializedName(string name) => null;
        public PrimitiveTypeCode GetUnderlyingEnumType(object? type) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(object? type) => type is Type;
    }
}
