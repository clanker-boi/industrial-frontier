using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;

// Usage: IndustrialFrontier.AssemblyPolicy <assembly.dll>
// Prints one JSON object: assembly identity, assembly references, assembly-level attributes with decoded
// arguments, every type definition with its member names, and every user string. Exit 2 on bad input.
if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: IndustrialFrontier.AssemblyPolicy <assembly.dll>");
    return 2;
}

using var stream = File.OpenRead(args[0]);
using var pe = new PEReader(stream);
if (!pe.HasMetadata)
{
    Console.Error.WriteLine("Not a managed assembly.");
    return 2;
}
var md = pe.GetMetadataReader();
var provider = new AttributeTypes();
var definition = md.GetAssemblyDefinition();

string TypeName(EntityHandle handle) => handle.Kind switch
{
    HandleKind.TypeDefinition => FullName(md, (TypeDefinitionHandle)handle),
    HandleKind.TypeReference => RefName(md, (TypeReferenceHandle)handle),
    _ => "?"
};

string AttributeType(CustomAttribute attribute) => attribute.Constructor.Kind switch
{
    HandleKind.MemberReference => TypeName(md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent),
    HandleKind.MethodDefinition => FullName(md, md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()),
    _ => "?"
};

object? Attribute(CustomAttribute attribute)
{
    string?[]? values = null;
    try
    {
        var decoded = attribute.DecodeValue(provider);
        values = decoded.FixedArguments.Select(a => a.Value switch
        {
            null => null,
            ImmutableArray<CustomAttributeTypedArgument<string>> array => "[" + string.Join(",", array.Select(e => e.Value?.ToString())) + "]",
            var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)
        }).ToArray();
    }
    catch (Exception ex) when (ex is BadImageFormatException or NotSupportedException or InvalidOperationException) { }
    return new { type = AttributeType(attribute), arguments = values };
}

var types = md.TypeDefinitions.Select(handle =>
{
    var type = md.GetTypeDefinition(handle);
    return new
    {
        @namespace = md.GetString(type.Namespace),
        name = md.GetString(type.Name),
        fullName = FullName(md, handle),
        methods = type.GetMethods().Select(m => md.GetString(md.GetMethodDefinition(m).Name)).Distinct().ToArray(),
        fields = type.GetFields().Select(f => md.GetString(md.GetFieldDefinition(f).Name)).ToArray(),
        properties = type.GetProperties().Select(p => md.GetString(md.GetPropertyDefinition(p).Name)).ToArray(),
        events = type.GetEvents().Select(e => md.GetString(md.GetEventDefinition(e).Name)).ToArray()
    };
}).ToArray();

var userStrings = new List<string>();
for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = md.GetNextHandle(handle))
    userStrings.Add(md.GetUserString(handle));

var result = new
{
    assembly = new { name = md.GetString(definition.Name), version = definition.Version.ToString() },
    assemblyReferences = md.AssemblyReferences.Select(r => md.GetString(md.GetAssemblyReference(r).Name)).ToArray(),
    assemblyAttributes = definition.GetCustomAttributes().Select(h => Attribute(md.GetCustomAttribute(h))).ToArray(),
    types,
    userStrings
};
Console.Out.Write(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = false }));
return 0;

static string FullName(MetadataReader md, TypeDefinitionHandle handle)
{
    var type = md.GetTypeDefinition(handle);
    var name = md.GetString(type.Name);
    var declaring = type.GetDeclaringType();
    if (!declaring.IsNil) return FullName(md, declaring) + "+" + name;
    var ns = md.GetString(type.Namespace);
    return ns.Length == 0 ? name : ns + "." + name;
}

static string RefName(MetadataReader md, TypeReferenceHandle handle)
{
    var type = md.GetTypeReference(handle);
    var name = md.GetString(type.Name);
    if (type.ResolutionScope.Kind == HandleKind.TypeReference)
        return RefName(md, (TypeReferenceHandle)type.ResolutionScope) + "+" + name;
    var ns = md.GetString(type.Namespace);
    return ns.Length == 0 ? name : ns + "." + name;
}

// Minimal decoder: enough for string, primitive, type and array arguments. Enums decode as Int32, which
// covers the attributes these checks read; anything else is recorded with null arguments.
internal sealed class AttributeTypes : ICustomAttributeTypeProvider<string>
{
    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
    public string GetSystemType() => "System.Type";
    public string GetSZArrayType(string elementType) => elementType + "[]";
    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        reader.GetString(reader.GetTypeDefinition(handle).Name);
    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
        reader.GetString(reader.GetTypeReference(handle).Name);
    public string GetTypeFromSerializedName(string name) => name;
    public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
    public bool IsSystemType(string type) => type == "System.Type";
}
