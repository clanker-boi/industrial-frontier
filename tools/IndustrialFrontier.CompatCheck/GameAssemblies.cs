using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace IndustrialFrontier.CompatCheck;

/// <summary>One game assembly read from the build folder: its metadata and an index of its types.</summary>
internal sealed class GameAssembly : IDisposable
{
    private readonly PEReader _pe;

    private GameAssembly(PEReader pe, MetadataReader md)
    {
        _pe = pe;
        Md = md;
        var definition = md.GetAssemblyDefinition();
        Name = md.GetString(definition.Name);
        Version = definition.Version.ToString();
        foreach (var handle in md.TypeDefinitions)
            Types[Names.Of(md, handle)] = handle;
        foreach (var handle in md.ExportedTypes)
            Exported[Names.Of(md, handle)] = handle;
        foreach (var attribute in definition.GetCustomAttributes())
            if (Attributes.TryGetStringArgument(md, attribute, "InternalsVisibleToAttribute", out var friend))
                _friends.Add(ParseFriend(friend));
    }

    public string Name { get; }
    public string Version { get; }
    public MetadataReader Md { get; }
    public Dictionary<string, TypeDefinitionHandle> Types { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ExportedTypeHandle> Exported { get; } = new(StringComparer.Ordinal);
    private readonly List<(string Name, string? PublicKey, bool Valid)> _friends = [];

    /// <summary>
    /// Whether an InternalsVisibleTo entry names the plugin. An entry with PublicKey= only matches a plugin signed
    /// with exactly that public key (an unsigned plugin never matches it). An entry with any other part
    /// (Version=, Culture=, PublicKeyToken=...) is not one the runtime honours, so it matches nothing.
    /// </summary>
    public bool IsFriend(string pluginName, byte[] pluginPublicKey)
    {
        var key = Convert.ToHexString(pluginPublicKey);
        foreach (var (name, publicKey, valid) in _friends)
        {
            if (!valid || !string.Equals(name, pluginName, StringComparison.OrdinalIgnoreCase)) continue;
            if (publicKey is null) return true;
            if (key.Length > 0 && string.Equals(publicKey, key, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static (string Name, string? PublicKey, bool Valid) ParseFriend(string entry)
    {
        var parts = entry.Split(',');
        var name = parts[0].Trim();
        string? publicKey = null;
        var valid = name.Length > 0;
        foreach (var part in parts.Skip(1))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0].Trim().Equals("PublicKey", StringComparison.OrdinalIgnoreCase) && publicKey is null)
                publicKey = pair[1].Trim();
            else
                valid = false;
        }
        return (name, publicKey, valid);
    }

    /// <summary>Reads a managed assembly, or returns null when the file is not one (a native DLL).</summary>
    public static GameAssembly? TryOpen(string path)
    {
        var pe = new PEReader(File.OpenRead(path));
        try
        {
            if (!pe.HasMetadata) { pe.Dispose(); return null; }
            var md = pe.GetMetadataReader();
            if (!md.IsAssembly) { pe.Dispose(); return null; }
            return new GameAssembly(pe, md);
        }
        catch (BadImageFormatException)
        {
            pe.Dispose();
            return null;
        }
    }

    public void Dispose() => _pe.Dispose();
}

/// <summary>
/// The game build being checked: a folder of assemblies, either the retail Game2 folder or a metadata-only
/// reference-stub folder (scripts/Publish-RefStubs.ps1 layout: one stub per GameAssembly plus ref-stubs.json).
/// Assemblies are found by simple name, the way the game folder probe finds them.
/// </summary>
internal sealed class GameBuild : IDisposable
{
    private readonly string _dir;
    private readonly Dictionary<string, GameAssembly?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public GameBuild(string dir) => _dir = dir;

    public bool Has(string name) => File.Exists(Path.Combine(_dir, name + ".dll"));

    public GameAssembly? Get(string name)
    {
        if (_cache.TryGetValue(name, out var cached)) return cached;
        var path = Path.Combine(_dir, name + ".dll");
        var assembly = File.Exists(path) ? GameAssembly.TryOpen(path) : null;
        _cache[name] = assembly;
        return assembly;
    }

    public void Dispose()
    {
        foreach (var assembly in _cache.Values) assembly?.Dispose();
        _cache.Clear();
    }
}

internal static class Attributes
{
    /// <summary>The attribute's type name (no namespace), for MemberRef and MethodDef constructors.</summary>
    public static string TypeName(MetadataReader md, CustomAttribute attribute)
    {
        var ctor = attribute.Constructor;
        EntityHandle parent = default;
        if (ctor.Kind == HandleKind.MemberReference) parent = md.GetMemberReference((MemberReferenceHandle)ctor).Parent;
        else if (ctor.Kind == HandleKind.MethodDefinition) parent = md.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType();
        return parent.Kind switch
        {
            HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name),
            HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
            _ => ""
        };
    }

    /// <summary>Reads the single string argument of an attribute with the given type name.</summary>
    public static bool TryGetStringArgument(MetadataReader md, CustomAttributeHandle handle, string typeName, out string value)
    {
        value = "";
        var attribute = md.GetCustomAttribute(handle);
        if (TypeName(md, attribute) != typeName) return false;
        try
        {
            var blob = md.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() != 1) return false; // prolog
            value = blob.ReadSerializedString() ?? "";
            return value.Length > 0;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}
