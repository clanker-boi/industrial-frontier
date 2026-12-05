using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace IndustrialFrontier.CompatCheck;

/// <summary>
/// Turns metadata handles and signature blobs into assembly-neutral canonical strings, so a signature read from the
/// plugin's MemberRef can be compared with one read from the game's MethodDef/FieldDef. Types compare by full name
/// ("Namespace.Outer/Nested"); which assembly holds them is checked separately for every TypeRef. Custom modifiers
/// (modreq/modopt) are part of the string because the runtime matches them too.
/// </summary>
internal static class Names
{
    public static string Of(MetadataReader md, TypeDefinitionHandle handle)
    {
        var type = md.GetTypeDefinition(handle);
        var name = md.GetString(type.Name);
        var declaring = type.GetDeclaringType();
        if (!declaring.IsNil) return Of(md, declaring) + "/" + name;
        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    public static string Of(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var name = md.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return Of(md, (TypeReferenceHandle)type.ResolutionScope) + "/" + name;
        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    public static string Of(MetadataReader md, ExportedTypeHandle handle)
    {
        var type = md.GetExportedType(handle);
        var name = md.GetString(type.Name);
        if (type.Implementation.Kind == HandleKind.ExportedType)
            return Of(md, (ExportedTypeHandle)type.Implementation) + "/" + name;
        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    /// <summary>The assembly a TypeRef points at (walking out of nested types), or null for module/self scopes.</summary>
    public static string? ScopeAssembly(MetadataReader md, TypeReferenceHandle handle)
    {
        EntityHandle scope = md.GetTypeReference(handle).ResolutionScope;
        while (scope.Kind == HandleKind.TypeReference)
            scope = md.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
        return scope.Kind == HandleKind.AssemblyReference
            ? md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name)
            : null;
    }

    public static string Method(MethodSignature<string> sig)
    {
        var head = sig.Header.IsInstance ? "instance " : "static ";
        if (sig.Header.CallingConvention == SignatureCallingConvention.VarArgs) head += "vararg ";
        var arity = sig.GenericParameterCount > 0 ? "<" + sig.GenericParameterCount + ">" : "";
        return head + sig.ReturnType + " " + arity + "(" + string.Join(", ", sig.ParameterTypes) + ")";
    }
}

/// <summary>
/// Canonical type strings for <see cref="SignatureDecoder{TType, TGenericContext}"/>. The generic context, when
/// given, substitutes class type parameters (!0, !1...) with the instantiation's arguments; without one they stay
/// as "!n", which is how a MemberRef on a generic instantiation and the generic definition both spell them.
/// </summary>
internal sealed class SignatureNames : ISignatureTypeProvider<string, ImmutableArray<string>>
{
    public static readonly SignatureNames Instance = new();

    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode switch
    {
        PrimitiveTypeCode.Boolean => "Boolean",
        PrimitiveTypeCode.Byte => "Byte",
        PrimitiveTypeCode.SByte => "SByte",
        PrimitiveTypeCode.Char => "Char",
        PrimitiveTypeCode.Int16 => "Int16",
        PrimitiveTypeCode.UInt16 => "UInt16",
        PrimitiveTypeCode.Int32 => "Int32",
        PrimitiveTypeCode.UInt32 => "UInt32",
        PrimitiveTypeCode.Int64 => "Int64",
        PrimitiveTypeCode.UInt64 => "UInt64",
        PrimitiveTypeCode.Single => "Single",
        PrimitiveTypeCode.Double => "Double",
        PrimitiveTypeCode.IntPtr => "IntPtr",
        PrimitiveTypeCode.UIntPtr => "UIntPtr",
        PrimitiveTypeCode.Object => "Object",
        PrimitiveTypeCode.String => "String",
        PrimitiveTypeCode.TypedReference => "TypedReference",
        PrimitiveTypeCode.Void => "Void",
        _ => typeCode.ToString()
    };

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => Names.Of(reader, handle);
    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => Names.Of(reader, handle);
    public string GetTypeFromSpecification(MetadataReader reader, ImmutableArray<string> genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    public string GetSZArrayType(string elementType) => elementType + "[]";
    public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', Math.Max(0, shape.Rank - 1)) + "]";
    public string GetByReferenceType(string elementType) => elementType + "&";
    public string GetPointerType(string elementType) => elementType + "*";
    public string GetPinnedType(string elementType) => elementType + " pinned";
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
        unmodifiedType + (isRequired ? " modreq(" : " modopt(") + modifier + ")";
    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
        genericType + "<" + string.Join(",", typeArguments) + ">";
    public string GetGenericTypeParameter(ImmutableArray<string> genericContext, int index) =>
        !genericContext.IsDefault && index < genericContext.Length ? genericContext[index] : "!" + index;
    public string GetGenericMethodParameter(ImmutableArray<string> genericContext, int index) => "!!" + index;
    public string GetFunctionPointerType(MethodSignature<string> signature) => "method " + Names.Method(signature);
}
