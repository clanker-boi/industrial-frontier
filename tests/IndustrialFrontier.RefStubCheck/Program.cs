using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;

// Usage: IndustrialFrontier.RefStubCheck <assembly.dll>
// Prints one JSON object describing what a metadata-only reference stub must (and must not) contain:
//   identity           name, version, culture, public key token ("" when not strong-named)
//   referenceAssembly  whether [ReferenceAssembly] is applied
//   methods            method definitions in total
//   methodsWithBody    method definitions with an IL body (RVA != 0)
//   trivialBodies      of those, bodies that are exactly "throw null" (ldnull; throw) or "ret": no real code
//   largestBody        the largest IL body in bytes
//   resources          manifest resources (embedded or linked)
//   fieldsWithData     fields with an initial-data RVA (static array initializers and the like)
//   userStrings        entries in the #US heap (string literals used by IL)
//   internalsVisibleTo friend assemblies named by [InternalsVisibleTo]
//   types              type definitions, how many are public or nested public/protected, and the names of the rest
// Exit 2 on bad input (missing file, not a PE image, or no metadata).
if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: IndustrialFrontier.RefStubCheck <assembly.dll>");
    return 2;
}

using var stream = File.OpenRead(args[0]);
using var pe = new PEReader(stream);
MetadataReader md;
try
{
    if (!pe.HasMetadata) throw new BadImageFormatException();
    md = pe.GetMetadataReader();
    if (!md.IsAssembly) throw new BadImageFormatException();
}
catch (BadImageFormatException)
{
    Console.Error.WriteLine("Not a managed assembly.");
    return 2;
}

var definition = md.GetAssemblyDefinition();
int methods = 0, withBody = 0, trivial = 0, largest = 0;
foreach (var handle in md.MethodDefinitions)
{
    methods++;
    var method = md.GetMethodDefinition(handle);
    if (method.RelativeVirtualAddress == 0) continue;
    withBody++;
    var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
    largest = Math.Max(largest, il.Length);
    // ldnull (0x14) throw (0x7A), or a lone ret (0x2A).
    if ((il.Length == 2 && il[0] == 0x14 && il[1] == 0x7A) || (il.Length == 1 && il[0] == 0x2A)) trivial++;
}

int types = 0, visible = 0;
var hidden = new List<string>();
foreach (var handle in md.TypeDefinitions)
{
    types++;
    var type = md.GetTypeDefinition(handle);
    var v = type.Attributes & TypeAttributes.VisibilityMask;
    if (v is TypeAttributes.Public or TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem) visible++;
    else hidden.Add(FullName(md, handle));
}

int fieldsWithData = 0;
foreach (var handle in md.FieldDefinitions)
    if (md.GetFieldDefinition(handle).GetRelativeVirtualAddress() != 0) fieldsWithData++;

string AttributeName(CustomAttributeHandle h)
{
    var ctor = md.GetCustomAttribute(h).Constructor;
    if (ctor.Kind != HandleKind.MemberReference) return "";
    var parent = md.GetMemberReference((MemberReferenceHandle)ctor).Parent;
    return parent.Kind == HandleKind.TypeReference ? md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name) : "";
}
var friends = definition.GetCustomAttributes()
    .Where(h => AttributeName(h) == "InternalsVisibleToAttribute")
    .Select(h =>
    {
        var blob = md.GetBlobReader(md.GetCustomAttribute(h).Value);
        blob.ReadUInt16(); // prolog
        return (blob.ReadSerializedString() ?? "").Split(',')[0].Trim();
    })
    .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();

bool referenceAssembly = definition.GetCustomAttributes().Any(h => AttributeName(h) == "ReferenceAssemblyAttribute");

var result = new
{
    identity = new
    {
        name = md.GetString(definition.Name),
        version = definition.Version.ToString(),
        culture = md.GetString(definition.Culture),
        publicKeyToken = Token(md.GetBlobBytes(definition.PublicKey))
    },
    referenceAssembly,
    methods,
    methodsWithBody = withBody,
    trivialBodies = trivial,
    largestBody = largest,
    resources = md.ManifestResources.Count,
    fieldsWithData,
    userStrings = CountUserStrings(md),
    internalsVisibleTo = friends,
    types,
    visibleTypes = visible,
    nonPublicTypes = hidden
};
Console.Out.Write(JsonSerializer.Serialize(result));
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

static int CountUserStrings(MetadataReader md)
{
    var count = 0;
    for (var h = MetadataTokens.UserStringHandle(1); !h.IsNil; h = md.GetNextHandle(h)) count++;
    return count;
}

// Lower-case hex public key token (the last 8 bytes of SHA-1 over the key, reversed), or "" when unsigned.
static string Token(byte[] key)
{
    if (key.Length == 0) return "";
    return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(key)[^8..].Reverse().ToArray()).ToLowerInvariant();
}
