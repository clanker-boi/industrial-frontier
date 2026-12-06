// Industrial Frontier offline game-compatibility check.
//
// An independent, metadata-only re-implementation of the reference check in Keen Software House's
// "prototype-engineers" toolkit (core/References.cs), which this project consulted as the reference design.
// That toolkit is distributed under the MIT License:
//
//   Copyright (c) 2026 Keen Software House s.r.o.
//
//   Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
//   documentation files (the "Software"), to deal in the Software without restriction, including without limitation
//   the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and
//   to permit persons to whom the Software is furnished to do so, subject to the following conditions:
//
//   The above copyright notice and this permission notice shall be included in all copies or substantial portions
//   of the Software.
//
//   THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO
//   THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
//   AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF
//   CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS
//   IN THE SOFTWARE.
//
// Differences from the toolkit: the toolkit's check runs inside the plugin and asks the runtime to resolve each
// token (Module.ResolveMember) against the loaded game. This one never loads anything. It reads both sides with
// System.Reflection.Metadata and matches names and canonical signatures itself, so it also works against
// metadata-only reference stubs, which the runtime refuses to load, and adds inheritance checks (sealed bases,
// new abstract/interface members, overrides of removed or sealed methods).
using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace IndustrialFrontier.CompatCheck;

public enum ProblemKind
{
    /// <summary>The plugin references an assembly that is neither in the game build, the framework nor beside the plugin.</summary>
    MissingAssembly,
    /// <summary>A referenced game type no longer exists (and is not forwarded).</summary>
    MissingType,
    /// <summary>A referenced game type exists but is no longer public.</summary>
    InaccessibleType,
    /// <summary>No field/method of that name exists on the type or its bases.</summary>
    MissingMember,
    /// <summary>The name exists, but not with the signature the plugin was compiled against.</summary>
    SignatureMismatch,
    /// <summary>The member exists with the same signature but is no longer accessible.</summary>
    InaccessibleMember,
    /// <summary>A plugin type derives from a game type that is now sealed.</summary>
    SealedBaseType,
    /// <summary>A plugin type does not implement an abstract or interface member the game type now declares.</summary>
    NotImplemented,
    /// <summary>A plugin method overrides a game method that is now sealed.</summary>
    OverridesSealed,
    /// <summary>A plugin method overrides a game virtual that no longer exists: the game would never call it.</summary>
    OverrideTargetMissing,
    /// <summary>A plugin calls a game method non-virtually (base.M(), ldftn) that is now abstract, or creates an instance of a game type that is now abstract.</summary>
    CallsAbstract,
    /// <summary>
    /// The generic constraints of a game method a plugin method overrides or implements differ from the plugin's, or a
    /// constrained game generic parameter is instantiated with an argument the checker cannot prove satisfies it.
    /// </summary>
    ConstraintMismatch
}

public sealed record CompatProblem(ProblemKind Kind, string Assembly, string Target, string Detail, IReadOnlyList<string> UsedBy);

/// <summary>Something that could not be decided from the given folder (e.g. a base type in an assembly it lacks).</summary>
public sealed record CompatWarning(string Assembly, string Target, string Detail);

public sealed record AssemblySummary(string Name, string ReferencedVersion, string? FoundVersion, int TypesChecked, int MembersChecked);

public sealed class CompatReport
{
    public required string Plugin { get; init; }
    public required string PluginVersion { get; init; }
    public List<AssemblySummary> Assemblies { get; } = [];
    public List<CompatProblem> Problems { get; } = [];
    public List<CompatWarning> Warnings { get; } = [];
    public bool Passed => Problems.Count == 0;
}

/// <summary>
/// Checks that every game type and member a compiled plugin references still resolves, with the same signature,
/// against a given game build folder. Reads metadata only.
/// </summary>
public sealed class CompatChecker : IDisposable
{
    private static readonly HashSet<string> RootTypes = new(StringComparer.Ordinal) { "System.Object", "System.ValueType", "System.Enum" };
    private static readonly HashSet<string> ObjectVirtuals = new(StringComparer.Ordinal) { "ToString", "Equals", "GetHashCode", "Finalize" };

    private readonly GameBuild _game;

    public CompatChecker(string gameDir)
    {
        if (!Directory.Exists(gameDir)) throw new DirectoryNotFoundException("Game build folder not found: " + gameDir);
        _game = new GameBuild(gameDir);
    }

    public void Dispose() => _game.Dispose();

    /// <summary>Framework assemblies are not part of the game build; anything else must be in it or beside the plugin.</summary>
    public static bool IsFramework(string name) =>
        name is "mscorlib" or "netstandard" or "System" or "WindowsBase"
        || name.StartsWith("System.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.", StringComparison.Ordinal);

    public CompatReport Check(string pluginPath)
    {
        using var pe = new PEReader(File.OpenRead(pluginPath));
        if (!pe.HasMetadata) throw new BadImageFormatException("Not a managed assembly: " + Path.GetFileName(pluginPath));
        var md = pe.GetMetadataReader();
        if (!md.IsAssembly) throw new BadImageFormatException("Not an assembly: " + Path.GetFileName(pluginPath));
        var dir = Path.GetDirectoryName(Path.GetFullPath(pluginPath))!;
        // Label: parent folder and file name only (e.g. "Player/IndustrialFrontier.SE2.Plugin.dll"), never a full path.
        var label = Path.GetFileName(dir) is { Length: > 0 } parent ? parent + "/" + Path.GetFileName(pluginPath) : Path.GetFileName(pluginPath);
        return new Run(this, pe, md, dir).Execute(label);
    }

    private readonly record struct Target(GameAssembly Asm, TypeDefinitionHandle Handle, ImmutableArray<string> Context)
    {
        public string Name => Names.Of(Asm.Md, Handle);
        public TypeDefinition Definition => Asm.Md.GetTypeDefinition(Handle);
    }

    private enum Stop { None, Root, Framework, Unavailable }

    private readonly record struct Chain(List<Target> Levels, Stop Stop, string StopName);

    private enum Lookup { Found, Mismatch, Missing, Unverifiable }

    private sealed class Run(CompatChecker owner, PEReader pe, MetadataReader md, string pluginDir)
    {
        private readonly GameBuild _game = owner._game;
        private readonly Dictionary<TypeReferenceHandle, Target> _resolved = [];
        private readonly Dictionary<string, (string Version, int Types, int Members)> _stats = new(StringComparer.Ordinal);
        private readonly HashSet<string> _ignoresAccessChecksTo = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(MethodDefinitionHandle Method, string Name, byte[] IL)> _bodies = [];
        // Member token (MethodSpecs also under their method's token) -> the opcodes of every IL use of it.
        private readonly Dictionary<int, List<OpCode>> _tokenUses = [];
        // IL bodies the instruction decoder could not read. A token mentioned in one cannot be proven safe.
        private readonly List<byte[]> _unreadableBodies = [];
        private List<(TypeDefinitionHandle Type, string Text)>? _mentions;
        private CompatReport _report = null!;
        private string _pluginName = "";
        private byte[] _pluginPublicKey = [];

        public CompatReport Execute(string fileName)
        {
            var definition = md.GetAssemblyDefinition();
            _pluginName = md.GetString(definition.Name);
            _pluginPublicKey = definition.PublicKey.IsNil ? [] : md.GetBlobBytes(definition.PublicKey);
            _report = new CompatReport { Plugin = fileName, PluginVersion = definition.Version.ToString() };
            foreach (var attribute in definition.GetCustomAttributes())
                if (Attributes.TryGetStringArgument(md, attribute, "IgnoresAccessChecksToAttribute", out var name))
                    _ignoresAccessChecksTo.Add(name);
            ReadBodies();
            ClassifyAssemblyReferences();
            CheckTypeReferences();
            CheckMemberReferences();
            CheckPluginTypes();
            CheckInstantiations();
            foreach (var (name, s) in _stats.OrderBy(p => p.Key, StringComparer.Ordinal))
                _report.Assemblies.Add(new AssemblySummary(name, s.Version, _game.Get(name)?.Version, s.Types, s.Members));
            return _report;
        }

        // ---- assemblies -------------------------------------------------------------------------------------

        private void ClassifyAssemblyReferences()
        {
            foreach (var handle in md.AssemblyReferences)
            {
                var reference = md.GetAssemblyReference(handle);
                var name = md.GetString(reference.Name);
                var version = reference.Version.ToString();
                if (_game.Has(name))
                {
                    if (_game.Get(name) is null)
                        Problem(ProblemKind.MissingAssembly, name, name, "the game build's " + name + ".dll is not a managed assembly", []);
                    _stats[name] = (version, 0, 0);
                }
                else if (!IsFramework(name) && !File.Exists(Path.Combine(pluginDir, name + ".dll")))
                {
                    Problem(ProblemKind.MissingAssembly, name, name, "not in the game build, the framework or beside the plugin", []);
                }
            }
        }

        private bool IsGame(string? assembly) => assembly is not null && _stats.ContainsKey(assembly) && _game.Get(assembly) is not null;

        private void Count(string assembly, bool member)
        {
            var s = _stats[assembly];
            _stats[assembly] = member ? s with { Members = s.Members + 1 } : s with { Types = s.Types + 1 };
        }

        // ---- type references --------------------------------------------------------------------------------

        private void CheckTypeReferences()
        {
            foreach (var handle in md.TypeReferences)
            {
                var scope = Names.ScopeAssembly(md, handle);
                if (!IsGame(scope)) continue;
                Count(scope!, member: false);
                var name = Names.Of(md, handle);
                var (target, missingAssembly) = Resolve(scope!, name, default);
                if (target is not { } found)
                {
                    var detail = missingAssembly is null ? "type not found" : "forwarded to " + missingAssembly + ", which is not in the game build";
                    Problem(ProblemKind.MissingType, scope!, name, detail, UsedBy(MetadataTokens.GetToken(handle)));
                    continue;
                }
                _resolved[handle] = found;
                if (!TypeAccessible(found, name))
                    Problem(ProblemKind.InaccessibleType, scope!, name, "type is no longer accessible to the plugin", UsedBy(MetadataTokens.GetToken(handle)));
            }
        }

        /// <summary>Finds a type by full name in a game assembly, following type forwarders.</summary>
        private (Target? Target, string? MissingAssembly) Resolve(string assembly, string fullName, ImmutableArray<string> context, int depth = 0)
        {
            var asm = _game.Get(assembly);
            if (asm is null) return (null, assembly);
            if (asm.Types.TryGetValue(fullName, out var handle)) return (new Target(asm, handle, context), null);
            if (depth < 8 && asm.Exported.TryGetValue(fullName, out var exported))
            {
                EntityHandle implementation = asm.Md.GetExportedType(exported).Implementation;
                while (implementation.Kind == HandleKind.ExportedType)
                    implementation = asm.Md.GetExportedType((ExportedTypeHandle)implementation).Implementation;
                if (implementation.Kind == HandleKind.AssemblyReference)
                {
                    var next = asm.Md.GetString(asm.Md.GetAssemblyReference((AssemblyReferenceHandle)implementation).Name);
                    return Resolve(next, fullName, context, depth + 1);
                }
            }
            return (null, null);
        }

        /// <summary>
        /// Every level of the type's nesting must be accessible. A protected nested level additionally needs every
        /// plugin type that mentions the type (or its nested types) to derive from the level's declaring type.
        /// </summary>
        private bool TypeAccessible(Target target, string referencedName)
        {
            if (_ignoresAccessChecksTo.Contains(target.Asm.Name)) return true;
            var md2 = target.Asm.Md;
            var handle = target.Handle;
            var friend = target.Asm.IsFriend(_pluginName, _pluginPublicKey);
            while (true)
            {
                var type = md2.GetTypeDefinition(handle);
                var declaring = type.GetDeclaringType();
                var ok = (type.Attributes & TypeAttributes.VisibilityMask) switch
                {
                    TypeAttributes.Public or TypeAttributes.NestedPublic => true,
                    TypeAttributes.NotPublic or TypeAttributes.NestedAssembly => friend,
                    TypeAttributes.NestedFamORAssem => friend || ReferencersDeriveFrom(referencedName, new Target(target.Asm, declaring, default)),
                    TypeAttributes.NestedFamily => ReferencersDeriveFrom(referencedName, new Target(target.Asm, declaring, default)),
                    TypeAttributes.NestedFamANDAssem => friend && ReferencersDeriveFrom(referencedName, new Target(target.Asm, declaring, default)),
                    _ => false // NestedPrivate
                };
                if (!ok) return false;
                if (declaring.IsNil) return true;
                handle = declaring;
            }
        }

        /// <summary>
        /// True when at least one plugin type mentions the type and every one that does (or a type it is nested in)
        /// derives from <paramref name="outer"/>. No mention found means it cannot be proven: false.
        /// </summary>
        private bool ReferencersDeriveFrom(string referencedName, Target outer)
        {
            var any = false;
            foreach (var (type, text) in Mentions())
            {
                // A type with IL the decoder cannot read may mention it too: it must qualify as well.
                if (!MentionsType(text, referencedName) && !text.Contains("<unreadable", StringComparison.Ordinal)) continue;
                any = true;
                var derives = false;
                for (var t = type; !t.IsNil && !derives; t = md.GetTypeDefinition(t).GetDeclaringType())
                    derives = DerivesFrom(t, outer);
                if (!derives) return false;
            }
            return any;
        }

        /// <summary>Whether a canonical type string names the type (or one nested in it), at a name boundary.</summary>
        internal static bool MentionsType(string text, string name)
        {
            for (var at = text.IndexOf(name, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
            {
                var end = at + name.Length;
                var startOk = at == 0 || text[at - 1] is ' ' or '<' or ',' or '(' or '[' or '|';
                var endOk = end == text.Length || text[end] is ' ' or '<' or '>' or ',' or ')' or '[' or ']' or '&' or '*' or '/' or '|';
                if (startOk && endOk) return true;
            }
            return false;
        }

        /// <summary>
        /// Per plugin type, one canonical string of every type it mentions: base type, interfaces, generic constraints,
        /// field and method signatures, locals, explicit implementations and every token its IL uses.
        /// </summary>
        private List<(TypeDefinitionHandle Type, string Text)> Mentions()
        {
            if (_mentions is not null) return _mentions;
            _mentions = [];
            foreach (var typeHandle in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(typeHandle);
                var parts = new List<string>();
                if (!type.BaseType.IsNil) parts.Add(TokenText(type.BaseType));
                foreach (var i in type.GetInterfaceImplementations()) parts.Add(TokenText(md.GetInterfaceImplementation(i).Interface));
                AddConstraints(parts, type.GetGenericParameters());
                foreach (var f in type.GetFields()) parts.Add(md.GetFieldDefinition(f).DecodeSignature(SignatureNames.Instance, default));
                foreach (var impl in type.GetMethodImplementations()) parts.Add(TokenText(md.GetMethodImplementation(impl).MethodDeclaration));
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = md.GetMethodDefinition(methodHandle);
                    parts.Add(Names.Method(method.DecodeSignature(SignatureNames.Instance, default)));
                    AddConstraints(parts, method.GetGenericParameters());
                    if (method.RelativeVirtualAddress == 0) continue;
                    var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                    if (!body.LocalSignature.IsNil)
                    {
                        var locals = md.GetStandaloneSignature(body.LocalSignature);
                        parts.AddRange(locals.DecodeLocalSignature(SignatureNames.Instance, default));
                    }
                    var il = body.GetILBytes() ?? [];
                    if (!IlMemberUses.TryRead(il, out var instructions, out _, out _))
                    {
                        parts.Add("<unreadable IL>");
                        continue;
                    }
                    foreach (var instruction in instructions)
                        if (instruction.UsesMemberToken || instruction.OpCode.OperandType is OperandType.InlineType or OperandType.InlineSig)
                            parts.Add(TokenText(MetadataTokens.EntityHandle(instruction.Operand)));
                }
                _mentions.Add((typeHandle, "|" + string.Join("|", parts) + "|"));
            }
            return _mentions;
        }

        private void AddConstraints(List<string> parts, GenericParameterHandleCollection parameters)
        {
            foreach (var p in parameters)
                foreach (var c in md.GetGenericParameter(p).GetConstraints())
                    parts.Add(TokenText(md.GetGenericParameterConstraint(c).Type));
        }

        /// <summary>A canonical string for any type, member or signature token in plugin metadata.</summary>
        private string TokenText(EntityHandle handle)
        {
            try
            {
                switch (handle.Kind)
                {
                    case HandleKind.TypeReference: return Names.Of(md, (TypeReferenceHandle)handle);
                    case HandleKind.TypeDefinition: return Names.Of(md, (TypeDefinitionHandle)handle);
                    case HandleKind.TypeSpecification: return md.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(SignatureNames.Instance, default);
                    case HandleKind.MemberReference:
                    {
                        var reference = md.GetMemberReference((MemberReferenceHandle)handle);
                        var signature = reference.GetKind() == MemberReferenceKind.Field
                            ? reference.DecodeFieldSignature(SignatureNames.Instance, default)
                            : Names.Method(reference.DecodeMethodSignature(SignatureNames.Instance, default));
                        return TokenText(reference.Parent) + " " + signature;
                    }
                    case HandleKind.MethodSpecification:
                    {
                        var spec = md.GetMethodSpecification((MethodSpecificationHandle)handle);
                        return TokenText(spec.Method) + " <" + string.Join(",", spec.DecodeSignature(SignatureNames.Instance, default)) + ">";
                    }
                    case HandleKind.MethodDefinition:
                    {
                        var method = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                        return Names.Of(md, method.GetDeclaringType()) + " " + Names.Method(method.DecodeSignature(SignatureNames.Instance, default));
                    }
                    case HandleKind.FieldDefinition:
                    {
                        var field = md.GetFieldDefinition((FieldDefinitionHandle)handle);
                        return Names.Of(md, field.GetDeclaringType()) + " " + field.DecodeSignature(SignatureNames.Instance, default);
                    }
                    case HandleKind.StandaloneSignature:
                    {
                        var signature = md.GetStandaloneSignature((StandaloneSignatureHandle)handle);
                        return signature.GetKind() == StandaloneSignatureKind.Method
                            ? Names.Method(signature.DecodeMethodSignature(SignatureNames.Instance, default))
                            : string.Join(" ", signature.DecodeLocalSignature(SignatureNames.Instance, default));
                    }
                    default: return "";
                }
            }
            catch (BadImageFormatException) { return "<unreadable>"; }
        }

        // ---- member references ------------------------------------------------------------------------------

        private void CheckMemberReferences()
        {
            foreach (var handle in md.MemberReferences)
            {
                var reference = md.GetMemberReference(handle);
                if (ParentTarget(reference.Parent) is not { } parent) continue;
                var scope = parent.Scope;
                Count(scope, member: true);
                var name = md.GetString(reference.Name);
                var isField = reference.GetKind() == MemberReferenceKind.Field;
                var method = isField ? default : reference.DecodeMethodSignature(SignatureNames.Instance, default);
                var signature = isField
                    ? reference.DecodeFieldSignature(SignatureNames.Instance, default)
                    : Names.Method(method);
                var label = parent.Name + "::" + name;
                var (result, access, declaring, isStatic, isAbstract, candidates, stop) = FindMember(parent.Target, name, isField, signature);
                var token = MetadataTokens.GetToken(handle);
                if (result == Lookup.Found && isField && FieldUseMismatch(token, isStatic) is { } fieldUse)
                {
                    Problem(ProblemKind.SignatureMismatch, scope, label, fieldUse + "; the game has " + (isStatic ? "static" : "instance") + " field " + signature, UsedBy(token));
                    continue;
                }
                if (result == Lookup.Found && !isField && AbstractUse(token, isAbstract, name, declaring!.Value) is { } abstractUse)
                    Problem(ProblemKind.CallsAbstract, scope, label, abstractUse, UsedBy(token));
                switch (result)
                {
                    case Lookup.Found when !MemberAccessible(access, declaring!.Value, isStatic, handle, isField, isField ? 0 : method.ParameterTypes.Length):
                        Problem(ProblemKind.InaccessibleMember, scope, label, Kind(isField) + " " + signature + " is no longer accessible", UsedBy(token));
                        break;
                    case Lookup.Mismatch:
                        Problem(ProblemKind.SignatureMismatch, scope, label,
                            "expected " + Kind(isField) + " " + signature + "; the game has " + string.Join(" | ", candidates.Distinct()), UsedBy(token));
                        break;
                    case Lookup.Missing:
                        Problem(ProblemKind.MissingMember, scope, label, "expected " + Kind(isField) + " " + signature, UsedBy(token));
                        break;
                    case Lookup.Unverifiable:
                        Problem(ProblemKind.MissingMember, scope, label,
                            "could not verify required " + Kind(isField) + " " + signature + ": base hierarchy could not be resolved at " + stop, UsedBy(token));
                        break;
                }
            }
        }

        private static string Kind(bool isField) => isField ? "field" : "method";

        /// <summary>The game type a MemberRef's parent names: a game TypeRef, or a generic instantiation of one.</summary>
        private (Target Target, string Scope, string Name)? ParentTarget(EntityHandle parent)
        {
            TypeReferenceHandle typeRef;
            if (parent.Kind == HandleKind.TypeReference) typeRef = (TypeReferenceHandle)parent;
            else if (parent.Kind == HandleKind.TypeSpecification
                     && GenericInstance(md, md.GetTypeSpecification((TypeSpecificationHandle)parent).Signature, default) is { Generic.Kind: HandleKind.TypeReference } instance)
                typeRef = (TypeReferenceHandle)instance.Generic;
            else return null;
            if (!_resolved.TryGetValue(typeRef, out var target)) return null; // not a game type, or already reported missing
            return (target, Names.ScopeAssembly(md, typeRef)!, Names.Of(md, typeRef));
        }

        private (Lookup Result, MethodAttributes Access, Target? Declaring, bool IsStatic, bool IsAbstract, List<string> Candidates, string Stop) FindMember(Target start, string name, bool isField, string signature)
        {
            var candidates = new List<string>();
            var chain = Walk(start);
            // Constructors are never inherited.
            var constructor = !isField && name is (".ctor" or ".cctor");
            foreach (var level in constructor ? chain.Levels.Take(1) : chain.Levels)
            {
                var levelMd = level.Asm.Md;
                var type = level.Definition;
                if (isField)
                {
                    foreach (var fieldHandle in type.GetFields())
                    {
                        var field = levelMd.GetFieldDefinition(fieldHandle);
                        if (levelMd.GetString(field.Name) != name) continue;
                        var found = field.DecodeSignature(SignatureNames.Instance, default);
                        if (found == signature)
                            return (Lookup.Found, (MethodAttributes)(field.Attributes & FieldAttributes.FieldAccessMask),
                                level, (field.Attributes & FieldAttributes.Static) != 0, false, candidates, "");
                        candidates.Add("field " + found);
                    }
                }
                else
                {
                    foreach (var methodHandle in type.GetMethods())
                    {
                        var method = levelMd.GetMethodDefinition(methodHandle);
                        if (levelMd.GetString(method.Name) != name) continue;
                        var found = Names.Method(method.DecodeSignature(SignatureNames.Instance, default));
                        if (found == signature)
                            return (Lookup.Found, method.Attributes & MethodAttributes.MemberAccessMask,
                                level, (method.Attributes & MethodAttributes.Static) != 0, (method.Attributes & MethodAttributes.Abstract) != 0, candidates, "");
                        candidates.Add("method " + found);
                    }
                }
            }
            if (!constructor && chain.Stop == Stop.Unavailable) return (Lookup.Unverifiable, 0, null, false, false, candidates, chain.StopName);
            return (candidates.Count > 0 ? Lookup.Mismatch : Lookup.Missing, 0, null, false, false, candidates, chain.StopName);
        }

        /// <summary>
        /// A field signature does not say static or instance: the IL opcodes that use it do. Any use of the other kind
        /// is a mismatch, and so is a use in IL the decoder cannot read. Null when every use matches.
        /// </summary>
        private string? FieldUseMismatch(int token, bool isStatic)
        {
            var uses = _tokenUses.TryGetValue(token, out var list) ? list : [];
            var staticUse = uses.Any(code => code == OpCodes.Ldsfld || code == OpCodes.Ldsflda || code == OpCodes.Stsfld);
            var instanceUse = uses.Any(code => code == OpCodes.Ldfld || code == OpCodes.Ldflda || code == OpCodes.Stfld);
            if (isStatic && instanceUse) return "the plugin uses it as an instance field";
            if (!isStatic && staticUse) return "the plugin uses it as a static field";
            if (InUnreadableBody(token)) return "could not verify how the plugin uses it (unreadable IL)";
            return null;
        }

        /// <summary>
        /// A non-virtual call or ldftn of an abstract method, or newobj of a now-abstract type, fails at runtime.
        /// A use in IL the decoder cannot read is not proven safe either. Null when there is no such use.
        /// </summary>
        private string? AbstractUse(int token, bool isAbstract, string name, Target declaring)
        {
            var abstractType = name == ".ctor" && (declaring.Definition.Attributes & TypeAttributes.Abstract) != 0;
            if (!isAbstract && !abstractType) return null;
            var uses = _tokenUses.TryGetValue(token, out var list) ? list : [];
            if (isAbstract && uses.Any(code => code == OpCodes.Call || code == OpCodes.Ldftn))
                return "the method is now abstract, but the plugin calls it non-virtually (base call or ldftn)";
            if (abstractType && uses.Any(code => code == OpCodes.Newobj))
                return "the type is now abstract, but the plugin creates instances of it";
            if (InUnreadableBody(token))
                return "the " + (isAbstract ? "method" : "type") + " is now abstract, and the plugin uses it in IL the checker cannot read";
            return null;
        }

        /// <summary>Whether the token, or a MethodSpec of it, appears in an IL body the decoder could not read (a byte scan).</summary>
        private bool InUnreadableBody(int token)
        {
            if (_unreadableBodies.Count == 0) return false;
            var tokens = new List<int> { token };
            for (var row = 1; row <= md.GetTableRowCount(TableIndex.MethodSpec); row++)
            {
                var spec = MetadataTokens.MethodSpecificationHandle(row);
                if (MetadataTokens.GetToken(md.GetMethodSpecification(spec).Method) == token) tokens.Add(MetadataTokens.GetToken(spec));
            }
            foreach (var il in _unreadableBodies)
                foreach (var t in tokens)
                    if (ContainsToken(il, t)) return true;
            return false;
        }

        private static bool ContainsToken(byte[] il, int token)
        {
            byte b0 = (byte)token, b1 = (byte)(token >> 8), b2 = (byte)(token >> 16), b3 = (byte)(token >> 24);
            for (var i = 0; i + 3 < il.Length; i++)
                if (il[i] == b0 && il[i + 1] == b1 && il[i + 2] == b2 && il[i + 3] == b3) return true;
            return false;
        }

        // Field and method access masks have the same values.
        private bool MemberAccessible(MethodAttributes access, Target declaring, bool isStatic,
            MemberReferenceHandle reference, bool isField, int argumentCount)
        {
            if (access == MethodAttributes.Public || _ignoresAccessChecksTo.Contains(declaring.Asm.Name)) return true;
            if ((access is MethodAttributes.Assembly or MethodAttributes.FamORAssem) && declaring.Asm.IsFriend(_pluginName, _pluginPublicKey))
                return true;
            if (access is not (MethodAttributes.Family or MethodAttributes.FamORAssem)) return false;

            var tokens = new HashSet<int> { MetadataTokens.GetToken(reference) };
            for (var row = 1; row <= md.GetTableRowCount(TableIndex.MethodSpec); row++)
            {
                var spec = MetadataTokens.MethodSpecificationHandle(row);
                if (md.GetMethodSpecification(spec).Method == reference) tokens.Add(MetadataTokens.GetToken(spec));
            }
            // An explicit override is not a call site. Do not infer its access from an unrelated IL use.
            foreach (var type in md.TypeDefinitions)
                foreach (var implementation in md.GetTypeDefinition(type).GetMethodImplementations())
                    if (md.GetMethodImplementation(implementation).MethodDeclaration == reference) return false;

            var member = md.GetMemberReference(reference);
            var constructor = !isField && md.StringComparer.Equals(member.Name, ".ctor");
            var foundUse = false;
            foreach (var (handle, _, il) in _bodies)
            {
                if (!IlMemberUses.TryRead(il, out var instructions, out var branchTargets, out var thisMayBeChanged)) return false;
                var method = md.GetMethodDefinition(handle);
                var caller = method.GetDeclaringType();
                for (var i = 0; i < instructions.Count; i++)
                {
                    var use = instructions[i];
                    if (!use.UsesMemberToken || !tokens.Contains(use.Operand)) continue;
                    foundUse = true;
                    if (isStatic)
                    {
                        if (!DerivesFrom(caller, declaring)) return false;
                        continue;
                    }

                    if (thisMayBeChanged || (method.Attributes & MethodAttributes.Static) != 0) return false;
                    var receiver = constructor
                        ? FindConstructorReceiver(instructions, i, argumentCount, method, member.Parent, declaring)
                        : FindInstanceReceiver(instructions, i, caller, declaring, isField, argumentCount);
                    if (receiver < 0) return false;

                    // Control may enter at the load, but it cannot bypass that load or any following proof instruction.
                    var regions = pe.GetMethodBody(method.RelativeVirtualAddress).ExceptionRegions;
                    for (var next = receiver + 1; next <= i; next++)
                    {
                        var offset = instructions[next].Offset;
                        if (branchTargets.Contains(offset)
                            || regions.Any(r => r.HandlerOffset == offset || (r.Kind == ExceptionRegionKind.Filter && r.FilterOffset == offset)))
                            return false;
                    }
                }
            }
            return foundUse;
        }

        private int FindConstructorReceiver(List<IlMemberUses.Instruction> instructions, int index, int argumentCount,
            MethodDefinition method, EntityHandle parent, Target declaring)
        {
            if (instructions[index].OpCode != OpCodes.Call || !md.StringComparer.Equals(method.Name, ".ctor"))
                return -1;
            var caller = method.GetDeclaringType();
            var baseType = md.GetTypeDefinition(caller).BaseType;
            if (GameType(baseType) is not { } directBase || directBase.Target.Asm != declaring.Asm || directBase.Target.Handle != declaring.Handle)
                return -1;
            // The direct base and the MemberRef must name the same constructed type, not just the same generic definition.
            if (declaring.Definition.GetGenericParameters().Count != 0
                && (parent.Kind != HandleKind.TypeSpecification || baseType.Kind != HandleKind.TypeSpecification
                    || !md.GetBlobBytes(md.GetTypeSpecification((TypeSpecificationHandle)parent).Signature)
                        .AsSpan().SequenceEqual(md.GetBlobBytes(md.GetTypeSpecification((TypeSpecificationHandle)baseType).Signature))))
                return -1;

            var receiver = index - argumentCount - 1;
            if (receiver < 0 || instructions[receiver].LoadedArgument != 0) return -1;
            for (var i = receiver + 1; i < index; i++)
                if (instructions[i].LoadedArgument is not > 0) return -1;
            return receiver;
        }

        private int FindInstanceReceiver(List<IlMemberUses.Instruction> instructions, int index, TypeDefinitionHandle caller,
            Target declaring, bool isField, int argumentCount)
        {
            var code = instructions[index].OpCode;
            var direct = isField ? code == OpCodes.Ldfld || code == OpCodes.Ldflda
                : code == OpCodes.Call || code == OpCodes.Callvirt || code == OpCodes.Ldvirtftn;
            if (index < 1 || !direct || argumentCount != 0) return -1;

            if (instructions[index - 1].LoadedArgument == 0 && DerivesFrom(caller, declaring)) return index - 1;
            if (index < 2 || instructions[index - 2].LoadedArgument != 0 || instructions[index - 1].OpCode != OpCodes.Ldfld)
                return -1;

            // C# can lower a lambda to a nested type. Derive family access from the nesting and the receiver's
            // declared type, not the nested type name, a compiler-generated attribute, or the field name.
            var token = MetadataTokens.EntityHandle(instructions[index - 1].Operand);
            if (token.Kind != HandleKind.FieldDefinition) return -1;
            var field = md.GetFieldDefinition((FieldDefinitionHandle)token);
            if (field.GetDeclaringType() != caller) return -1;
            var type = md.GetBlobReader(field.Signature);
            if (type.ReadSignatureHeader().Kind != SignatureKind.Field || type.ReadByte() != (byte)SignatureTypeKind.Class)
                return -1;
            var fieldType = type.ReadTypeHandle();
            for (var enclosing = md.GetTypeDefinition(caller).GetDeclaringType(); !enclosing.IsNil;
                enclosing = md.GetTypeDefinition(enclosing).GetDeclaringType())
                if (fieldType == enclosing && DerivesFrom(enclosing, declaring)) return index - 2;
            return -1;
        }

        private bool DerivesFrom(TypeDefinitionHandle caller, Target declaring)
        {
            // For a generic instantiation, matching only the definition does not prove family access.
            if (declaring.Definition.GetGenericParameters().Count != 0) return false;
            var visited = new HashSet<TypeDefinitionHandle>();
            while (visited.Add(caller))
            {
                var baseType = md.GetTypeDefinition(caller).BaseType;
                if (BaseDefinition(baseType) is { } pluginBase)
                {
                    caller = pluginBase;
                    continue;
                }
                return GameType(baseType) is { } gameBase
                    && Walk(gameBase.Target).Levels.Any(level => level.Asm == declaring.Asm && level.Handle == declaring.Handle);
            }
            return false;
        }

        // ---- inheritance ------------------------------------------------------------------------------------

        /// <summary>A game type and its game base types, most derived first, with generic arguments substituted.</summary>
        private Chain Walk(Target start)
        {
            var levels = new List<Target> { start };
            var current = start;
            while (levels.Count < 64)
            {
                var baseHandle = current.Definition.BaseType;
                if (baseHandle.IsNil) return new Chain(levels, Stop.None, "");
                var (next, stop, stopName) = Step(current.Asm, baseHandle, current.Context);
                if (next is not { } found) return new Chain(levels, stop, stopName);
                levels.Add(found);
                current = found;
            }
            return new Chain(levels, Stop.Unavailable, "(hierarchy too deep)");
        }

        /// <summary>Resolves a base/interface handle written inside a game assembly.</summary>
        private (Target? Next, Stop Stop, string StopName) Step(GameAssembly asm, EntityHandle handle, ImmutableArray<string> context)
        {
            var asmMd = asm.Md;
            var arguments = ImmutableArray<string>.Empty;
            if (handle.Kind == HandleKind.TypeSpecification)
            {
                var instance = GenericInstance(asmMd, asmMd.GetTypeSpecification((TypeSpecificationHandle)handle).Signature, context);
                if (instance is null) return (null, Stop.Unavailable, "(unsupported base type signature)");
                handle = instance.Value.Generic;
                arguments = instance.Value.Arguments;
            }
            if (handle.Kind == HandleKind.TypeDefinition) return (new Target(asm, (TypeDefinitionHandle)handle, arguments), Stop.None, "");
            if (handle.Kind != HandleKind.TypeReference) return (null, Stop.Unavailable, "(unsupported base type)");
            var typeRef = (TypeReferenceHandle)handle;
            var name = Names.Of(asmMd, typeRef);
            var scope = Names.ScopeAssembly(asmMd, typeRef);
            if (scope is null) return (null, Stop.Unavailable, name);
            if (!_game.Has(scope) && IsFramework(scope)) return (null, RootTypes.Contains(name) ? Stop.Root : Stop.Framework, name);
            var (target, _) = Resolve(scope, name, arguments);
            return target is { } found ? (found, Stop.None, "") : (null, Stop.Unavailable, name + " (" + scope + ")");
        }

        private void CheckPluginTypes()
        {
            foreach (var typeHandle in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(typeHandle);
                var typeName = Names.Of(md, typeHandle);
                if (typeName == "<Module>") continue;
                var isInterface = (type.Attributes & TypeAttributes.Interface) != 0;
                var isAbstract = (type.Attributes & TypeAttributes.Abstract) != 0;
                var usedBy = new[] { typeName };

                // The plugin's own part of the hierarchy (this type and plugin base classes), then the first game base.
                var pluginLevels = new List<TypeDefinitionHandle> { typeHandle };
                var baseHandle = type.BaseType;
                while (BaseDefinition(baseHandle) is { } pluginBase && pluginLevels.Count < 64 && !pluginLevels.Contains(pluginBase))
                {
                    pluginLevels.Add(pluginBase);
                    baseHandle = md.GetTypeDefinition(pluginBase).BaseType;
                }
                var gameBase = GameType(baseHandle);
                if (gameBase is { } directBase && pluginLevels.Count == 1 && (directBase.Target.Definition.Attributes & TypeAttributes.Sealed) != 0)
                    Problem(ProblemKind.SealedBaseType, directBase.Scope, directBase.Target.Name, typeName + " derives from it, but it is now sealed", usedBy);

                // What the plugin side (this type and its plugin base classes) provides:
                //   overrides     non-abstract virtuals that override (not newslot). Only these satisfy an abstract member of
                //                 a game base class, and only when no plugin level re-declares the key as newslot.
                //   slots         public virtuals (abstract ones too: an abstract class may leave a slot abstract). Only these
                //                 satisfy an interface member by name and signature. A non-virtual method never does.
                //   explicitImpl  explicit implementations (MethodImpl) by "declaring type::name", with their plugin bodies.
                var overrides = new HashSet<string>(StringComparer.Ordinal);
                var newSlots = new HashSet<string>(StringComparer.Ordinal);
                var slots = new Dictionary<string, MethodDefinitionHandle>(StringComparer.Ordinal);
                var explicitImpl = new HashSet<string>(StringComparer.Ordinal);
                var explicitBodies = new Dictionary<string, List<MethodDefinitionHandle>>(StringComparer.Ordinal);
                foreach (var level in pluginLevels)
                {
                    var levelType = md.GetTypeDefinition(level);
                    foreach (var methodHandle in levelType.GetMethods())
                    {
                        var method = md.GetMethodDefinition(methodHandle);
                        var attributes = method.Attributes;
                        if ((attributes & MethodAttributes.Virtual) == 0) continue;
                        var key = Key(md, method, default);
                        if ((attributes & MethodAttributes.NewSlot) != 0) newSlots.Add(key);
                        else if ((attributes & MethodAttributes.Abstract) == 0) overrides.Add(key);
                        if ((attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public) slots.TryAdd(key, methodHandle);
                    }
                    foreach (var implHandle in levelType.GetMethodImplementations())
                    {
                        var implementation = md.GetMethodImplementation(implHandle);
                        if (ExplicitKey(md, implementation.MethodDeclaration) is not { } k) continue;
                        explicitImpl.Add(k);
                        if (implementation.MethodBody.Kind != HandleKind.MethodDefinition) continue;
                        if (!explicitBodies.TryGetValue(k, out var bodies)) explicitBodies[k] = bodies = [];
                        bodies.Add((MethodDefinitionHandle)implementation.MethodBody);
                    }
                }
                overrides.ExceptWith(newSlots);

                var chain = gameBase is { } g ? Walk(g.Target) : new Chain([], Stop.None, "");
                // key -> (sealed, generic constraints) of the most derived game declaration.
                var chainVirtuals = new Dictionary<string, (bool Sealed, string Constraints)>(StringComparer.Ordinal);
                var gameOverrides = new HashSet<string>(StringComparer.Ordinal); // non-abstract, not newslot, more derived than the level being read
                var gameSlots = new HashSet<string>(StringComparer.Ordinal);     // public virtuals of game base classes
                foreach (var level in chain.Levels)
                {
                    var levelMd = level.Asm.Md;
                    foreach (var methodHandle in level.Definition.GetMethods())
                    {
                        var method = levelMd.GetMethodDefinition(methodHandle);
                        var attributes = method.Attributes;
                        // A non-virtual method satisfies neither an abstract member nor an interface slot.
                        if ((attributes & MethodAttributes.Virtual) == 0) continue;
                        var key = Key(levelMd, method, level.Context);
                        var abstractMethod = (attributes & MethodAttributes.Abstract) != 0;
                        if (abstractMethod && !isAbstract && !isInterface && !overrides.Contains(key) && !gameOverrides.Contains(key)
                            && !explicitImpl.Contains(level.Name + "::" + levelMd.GetString(method.Name)))
                        {
                            var scope = gameBase!.Value.Scope;
                            Problem(ProblemKind.NotImplemented, scope, level.Name + "::" + levelMd.GetString(method.Name),
                                typeName + " does not override abstract " + key, usedBy);
                        }
                        if (!abstractMethod && (attributes & MethodAttributes.NewSlot) == 0) gameOverrides.Add(key);
                        if ((attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public) gameSlots.Add(key);
                        chainVirtuals.TryAdd(key, ((attributes & MethodAttributes.Final) != 0, Constraints(levelMd, method.GetGenericParameters(), level.Context)));
                    }
                }

                // Overrides (virtual, not newslot) declared on this type.
                if (gameBase is { } overrideBase)
                {
                    foreach (var methodHandle in type.GetMethods())
                    {
                        var method = md.GetMethodDefinition(methodHandle);
                        var attributes = method.Attributes;
                        if ((attributes & MethodAttributes.Virtual) == 0 || (attributes & MethodAttributes.NewSlot) != 0) continue;
                        var key = Key(md, method, default);
                        if (PluginBaseDeclaresVirtual(pluginLevels, key)) continue;
                        var name = md.GetString(method.Name);
                        var label = typeName + "::" + name;
                        if (chainVirtuals.TryGetValue(key, out var overridden))
                        {
                            if (overridden.Sealed)
                                Problem(ProblemKind.OverridesSealed, overrideBase.Scope, overrideBase.Target.Name + "::" + name, label + " overrides it, but it is now sealed", usedBy);
                            else if (overridden.Constraints != Constraints(md, method.GetGenericParameters(), default))
                                Problem(ProblemKind.ConstraintMismatch, overrideBase.Scope, overrideBase.Target.Name + "::" + name,
                                    label + " overrides " + key + ", but the game method's generic constraints changed", usedBy);
                        }
                        else if (chain.Stop == Stop.Root && !ObjectVirtuals.Contains(name))
                        {
                            Problem(ProblemKind.OverrideTargetMissing, overrideBase.Scope, overrideBase.Target.Name + "::" + name,
                                label + " overrides " + key + ", which no game base type declares any more", usedBy);
                        }
                    }
                }

                // Interfaces declared on this type (the compiler lists inherited interfaces too).
                if (isInterface) continue;
                var interfaces = new List<(Target Target, string Scope)>();
                foreach (var implHandle in type.GetInterfaceImplementations())
                    if (GameType(md.GetInterfaceImplementation(implHandle).Interface) is { } found) interfaces.Add(found);
                // Explicit implementations the game side provides: in game base classes, and default-interface
                // overrides one game interface declares for another (e.g. a generic interface implementing its
                // non-generic base).
                var gameExplicit = new HashSet<string>(StringComparer.Ordinal);
                foreach (var provider in chain.Levels.Concat(interfaces.Select(i => i.Target)))
                    foreach (var implHandle in provider.Definition.GetMethodImplementations())
                        if (ExplicitKey(provider.Asm.Md, provider.Asm.Md.GetMethodImplementation(implHandle).MethodDeclaration) is { } k) gameExplicit.Add(k);
                foreach (var iface in interfaces)
                {
                    var ifaceMd = iface.Target.Asm.Md;
                    foreach (var methodHandle in iface.Target.Definition.GetMethods())
                    {
                        var method = ifaceMd.GetMethodDefinition(methodHandle);
                        if ((method.Attributes & MethodAttributes.Abstract) == 0) continue; // default implementation
                        var key = Key(ifaceMd, method, iface.Target.Context);
                        var name = ifaceMd.GetString(method.Name);
                        var label = iface.Target.Name + "::" + name;
                        var constraints = Constraints(ifaceMd, method.GetGenericParameters(), iface.Target.Context);
                        var arity = method.GetGenericParameters().Count;
                        // The runtime prefers an explicit implementation, then a public virtual with the same name and signature.
                        if (explicitBodies.TryGetValue(label, out var bodies))
                        {
                            var sameArity = bodies.Select(md.GetMethodDefinition).Where(b => b.GetGenericParameters().Count == arity).ToList();
                            if (sameArity.Count == 0 || sameArity.Any(b => Constraints(md, b.GetGenericParameters(), default) != constraints))
                                Problem(ProblemKind.ConstraintMismatch, iface.Scope, label,
                                    typeName + " implements " + key + " explicitly, but the generic constraints or arity changed", usedBy);
                            continue;
                        }
                        if (explicitImpl.Contains(label) || gameExplicit.Contains(label)) continue;
                        if (slots.TryGetValue(key, out var slot))
                        {
                            if (Constraints(md, md.GetMethodDefinition(slot).GetGenericParameters(), default) != constraints)
                                Problem(ProblemKind.ConstraintMismatch, iface.Scope, label,
                                    typeName + " implements " + key + ", but the interface method's generic constraints changed", usedBy);
                            continue;
                        }
                        if (gameSlots.Contains(key)) continue;
                        var detail = chain.Stop == Stop.Unavailable
                            ? typeName + " does not implement " + key + " itself, and its base type " + chain.StopName + " (whose assembly is not in this folder) could not be checked"
                            : typeName + " does not implement " + key;
                        Problem(ProblemKind.NotImplemented, iface.Scope, label, detail, usedBy);
                    }
                }
            }
        }

        /// <summary>
        /// A canonical string of a method's generic parameters' constraints: per parameter, the special constraint flags
        /// (class, struct, new(), allows ref struct) and the sorted constraint types, with the class generic context
        /// substituted. Variance is not included (methods have none).
        /// </summary>
        private static string Constraints(MetadataReader reader, GenericParameterHandleCollection parameters, ImmutableArray<string> context)
        {
            if (parameters.Count == 0) return "";
            var parts = new List<string>();
            foreach (var handle in parameters)
            {
                var parameter = reader.GetGenericParameter(handle);
                var types = parameter.GetConstraints()
                    .Select(c => TypeText(reader, reader.GetGenericParameterConstraint(c).Type, context))
                    .Order(StringComparer.Ordinal);
                var flags = (int)(parameter.Attributes & ~GenericParameterAttributes.VarianceMask);
                parts.Add(flags + ":" + string.Join(",", types));
            }
            return string.Join(";", parts);
        }

        private static string TypeText(MetadataReader reader, EntityHandle handle, ImmutableArray<string> context) => handle.Kind switch
        {
            HandleKind.TypeReference => Names.Of(reader, (TypeReferenceHandle)handle),
            HandleKind.TypeDefinition => Names.Of(reader, (TypeDefinitionHandle)handle),
            HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(SignatureNames.Instance, context),
            _ => "?" + handle.Kind
        };

        // ---- generic instantiations ---------------------------------------------------------------------------

        /// <summary>
        /// Every instantiation of a game generic type or method anywhere in plugin metadata (type and method specs,
        /// signatures, locals): each argument must provably satisfy the game parameter's current constraints. The
        /// plugin does not record the constraints it was compiled against, so anything unproven is a break.
        /// </summary>
        private void CheckInstantiations()
        {
            var recorder = new InstantiationRecorder();
            void Decode(Action action)
            {
                try { action(); } catch (BadImageFormatException) { }
            }
            for (var row = 1; row <= md.GetTableRowCount(TableIndex.TypeSpec); row++)
            {
                var handle = MetadataTokens.TypeSpecificationHandle(row);
                Decode(() => md.GetTypeSpecification(handle).DecodeSignature(recorder, default));
            }
            // MemberRef signatures are not decoded: they repeat the callee's own declaration (its !n and !!n are the
            // callee's parameters), which the signature check already matched. A MemberRef's parent is a TypeSpec above.
            foreach (var handle in md.MethodDefinitions) Decode(() => md.GetMethodDefinition(handle).DecodeSignature(recorder, default));
            foreach (var handle in md.FieldDefinitions) Decode(() => md.GetFieldDefinition(handle).DecodeSignature(recorder, default));
            for (var row = 1; row <= md.GetTableRowCount(TableIndex.StandAloneSig); row++)
            {
                var signature = md.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle(row));
                Decode(() =>
                {
                    if (signature.GetKind() == StandaloneSignatureKind.Method) signature.DecodeMethodSignature(recorder, default);
                    else signature.DecodeLocalSignature(recorder, default);
                });
            }

            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (generic, arguments) in recorder.Instances)
            {
                if (generic.Kind != HandleKind.TypeReference || !_resolved.TryGetValue((TypeReferenceHandle)generic, out var target)) continue;
                var scope = Names.ScopeAssembly(md, (TypeReferenceHandle)generic)!;
                var context = arguments.Select(a => a.Text).ToImmutableArray();
                CheckArguments(target.Asm, target.Definition.GetGenericParameters(), context, arguments, scope, target.Name, reported);
            }

            for (var row = 1; row <= md.GetTableRowCount(TableIndex.MethodSpec); row++)
            {
                var spec = md.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row));
                if (spec.Method.Kind != HandleKind.MemberReference) continue;
                var reference = md.GetMemberReference((MemberReferenceHandle)spec.Method);
                if (ParentTarget(reference.Parent) is not { } parent) continue;
                ImmutableArray<Arg> arguments;
                try { arguments = spec.DecodeSignature(recorder, default); }
                catch (BadImageFormatException) { continue; }
                var name = md.GetString(reference.Name);
                var signature = Names.Method(reference.DecodeMethodSignature(SignatureNames.Instance, default));
                var label = parent.Name + "::" + name;
                if (FindMethod(parent.Target, name, signature) is not { } found) continue; // reported as a missing member
                // The parent's own type arguments (for a method on a generic instantiation) substitute !n in constraints.
                var typeContext = reference.Parent.Kind == HandleKind.TypeSpecification
                    && GenericInstance(md, md.GetTypeSpecification((TypeSpecificationHandle)reference.Parent).Signature, default) is { } instance
                        ? instance.Arguments : ImmutableArray<string>.Empty;
                CheckArguments(found.Asm, found.Asm.Md.GetMethodDefinition(found.Method).GetGenericParameters(), typeContext, arguments, parent.Scope, label, reported);
            }
        }

        private (GameAssembly Asm, MethodDefinitionHandle Method)? FindMethod(Target start, string name, string signature)
        {
            foreach (var level in Walk(start).Levels)
                foreach (var methodHandle in level.Definition.GetMethods())
                {
                    var method = level.Asm.Md.GetMethodDefinition(methodHandle);
                    if (level.Asm.Md.GetString(method.Name) == name && Names.Method(method.DecodeSignature(SignatureNames.Instance, default)) == signature)
                        return (level.Asm, methodHandle);
                }
            return null;
        }

        private void CheckArguments(GameAssembly asm, GenericParameterHandleCollection parameters, ImmutableArray<string> typeContext,
            ImmutableArray<Arg> arguments, string scope, string label, HashSet<string> reported)
        {
            var index = 0;
            foreach (var parameterHandle in parameters)
            {
                if (index >= arguments.Length) break;
                var argument = arguments[index++];
                var parameter = asm.Md.GetGenericParameter(parameterHandle);
                if (Satisfies(asm, parameter, typeContext, argument) is not { } why) continue;
                var detail = "type argument " + argument.Text + " for " + asm.Md.GetString(parameter.Name) + ": " + why;
                if (reported.Add(label + "|" + detail))
                    Problem(ProblemKind.ConstraintMismatch, scope, label, detail, []);
            }
        }

        /// <summary>Null when the argument provably satisfies the parameter's constraints, otherwise why not.</summary>
        private string? Satisfies(GameAssembly asm, GenericParameter parameter, ImmutableArray<string> typeContext, Arg argument)
        {
            var flags = parameter.Attributes & GenericParameterAttributes.SpecialConstraintMask & ~(GenericParameterAttributes)0x20; // allows ref struct is no restriction
            var constraints = parameter.GetConstraints().Select(c => TypeText(asm.Md, asm.Md.GetGenericParameterConstraint(c).Type, typeContext)).ToList();
            if (flags == 0 && constraints.Count == 0) return null;
            if (argument.Kind == ArgKind.GenericParameter) return PluginParameterSatisfies(argument, flags, constraints);
            if (argument.Kind == ArgKind.Unknown) return "the parameter is constrained and the argument cannot be checked";
            var valueType = argument.Kind == ArgKind.ValueType;
            if ((flags & GenericParameterAttributes.ReferenceTypeConstraint) != 0 && valueType) return "not a reference type";
            if ((flags & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0
                && (!valueType || argument.Text.StartsWith("System.Nullable`1<", StringComparison.Ordinal))) return "not a non-nullable value type";
            if ((flags & GenericParameterAttributes.DefaultConstructorConstraint) != 0 && !valueType && !HasPublicDefaultConstructor(argument))
                return "no public parameterless constructor could be found";
            foreach (var constraint in constraints)
            {
                if (constraint == "System.Object" || (constraint == "System.ValueType" && valueType && !argument.Text.StartsWith("System.Nullable`1<", StringComparison.Ordinal))) continue;
                if (constraint.Contains("!!", StringComparison.Ordinal) || !Hierarchy(argument).Contains(constraint))
                    return "cannot prove it derives from or implements " + constraint;
            }
            return null;
        }

        /// <summary>
        /// A plugin generic parameter as the argument. Where it is used (which method or type owns it) is not known
        /// here, so every plugin parameter of that kind and position must carry constraints that imply the game's.
        /// </summary>
        private string? PluginParameterSatisfies(Arg argument, GenericParameterAttributes flags, List<string> constraints)
        {
            var method = argument.Text.StartsWith("!!", StringComparison.Ordinal);
            var index = int.Parse(argument.Text.AsSpan(method ? 2 : 1), System.Globalization.CultureInfo.InvariantCulture);
            var candidates = 0;
            for (var row = 1; row <= md.GetTableRowCount(TableIndex.GenericParam); row++)
            {
                var candidate = md.GetGenericParameter(MetadataTokens.GenericParameterHandle(row));
                if (candidate.Index != index || (candidate.Parent.Kind == HandleKind.MethodDefinition) != method) continue;
                candidates++;
                var has = candidate.Attributes;
                var types = candidate.GetConstraints().Select(c => TokenText(md.GetGenericParameterConstraint(c).Type)).ToHashSet(StringComparer.Ordinal);
                var isStruct = (has & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
                if ((flags & GenericParameterAttributes.ReferenceTypeConstraint) != 0 && (has & GenericParameterAttributes.ReferenceTypeConstraint) == 0)
                    return "plugin type parameter " + argument.Text + " is not constrained to a reference type";
                if ((flags & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0 && !isStruct)
                    return "plugin type parameter " + argument.Text + " is not constrained to a value type";
                if ((flags & GenericParameterAttributes.DefaultConstructorConstraint) != 0 && !isStruct && (has & GenericParameterAttributes.DefaultConstructorConstraint) == 0)
                    return "plugin type parameter " + argument.Text + " has no new() constraint";
                foreach (var constraint in constraints)
                    if (constraint != "System.Object" && !(constraint == "System.ValueType" && isStruct) && !types.Contains(constraint))
                        return "plugin type parameter " + argument.Text + " is not constrained to " + constraint;
            }
            return candidates == 0 ? "plugin type parameter " + argument.Text + " could not be found" : null;
        }

        private bool HasPublicDefaultConstructor(Arg argument)
        {
            static bool Has(MetadataReader reader, TypeDefinition type)
            {
                if ((type.Attributes & (TypeAttributes.Abstract | TypeAttributes.Interface)) != 0) return false;
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    if (reader.GetString(method.Name) == ".ctor" && (method.Attributes & MethodAttributes.Static) == 0
                        && (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public
                        && method.DecodeSignature(SignatureNames.Instance, default).ParameterTypes.Length == 0) return true;
                }
                return false;
            }
            if (argument.Handle.Kind == HandleKind.TypeDefinition) return Has(md, md.GetTypeDefinition((TypeDefinitionHandle)argument.Handle));
            if (argument.Handle.Kind == HandleKind.TypeReference && _resolved.TryGetValue((TypeReferenceHandle)argument.Handle, out var target))
                return Has(target.Asm.Md, target.Definition);
            return false;
        }

        /// <summary>
        /// Names of the argument type, its base types and interfaces, as far as plugin and game metadata reach. Only
        /// non-generic plugin or game types are walked; anything else yields just the argument's own name.
        /// </summary>
        private HashSet<string> Hierarchy(Arg argument)
        {
            var names = new HashSet<string>(StringComparer.Ordinal) { argument.Text };
            if (!argument.Arguments.IsDefaultOrEmpty)
            {
                // A game generic type: walk it with its arguments substituted. A plugin generic type is not walked.
                if (argument.Handle.Kind == HandleKind.TypeReference && _resolved.TryGetValue((TypeReferenceHandle)argument.Handle, out var generic))
                    AddGameHierarchy(names, generic with { Context = argument.Arguments.Select(a => a.Text).ToImmutableArray() });
                return names;
            }
            var handle = argument.Handle;
            for (var depth = 0; depth < 64 && handle.Kind == HandleKind.TypeDefinition; depth++)
            {
                var type = md.GetTypeDefinition((TypeDefinitionHandle)handle);
                if (type.GetGenericParameters().Count != 0) return names;
                names.Add(Names.Of(md, (TypeDefinitionHandle)handle));
                foreach (var i in type.GetInterfaceImplementations()) names.Add(TokenText(md.GetInterfaceImplementation(i).Interface));
                if (type.BaseType.IsNil) return names;
                if (type.BaseType.Kind != HandleKind.TypeDefinition)
                {
                    names.Add(TokenText(type.BaseType));
                    if (GameType(type.BaseType) is { } gameBase) AddGameHierarchy(names, gameBase.Target);
                    return names;
                }
                handle = type.BaseType;
            }
            if (handle.Kind == HandleKind.TypeReference && _resolved.TryGetValue((TypeReferenceHandle)handle, out var target))
                AddGameHierarchy(names, target);
            return names;
        }

        private void AddGameHierarchy(HashSet<string> names, Target start)
        {
            var chain = Walk(start);
            foreach (var level in chain.Levels)
            {
                var levelMd = level.Asm.Md;
                names.Add(level.Context.IsDefaultOrEmpty ? level.Name : level.Name + "<" + string.Join(",", level.Context) + ">");
                foreach (var i in level.Definition.GetInterfaceImplementations())
                    names.Add(TypeText(levelMd, levelMd.GetInterfaceImplementation(i).Interface, level.Context));
            }
            if (chain.Stop is Stop.Framework or Stop.Root) names.Add(chain.StopName);
        }

        private bool PluginBaseDeclaresVirtual(List<TypeDefinitionHandle> pluginLevels, string key)
        {
            foreach (var level in pluginLevels.Skip(1))
                foreach (var methodHandle in md.GetTypeDefinition(level).GetMethods())
                {
                    var method = md.GetMethodDefinition(methodHandle);
                    if ((method.Attributes & MethodAttributes.Virtual) != 0 && Key(md, method, default) == key) return true;
                }
            return false;
        }

        /// <summary>A plugin base class (possibly a generic instantiation of one) defined in the plugin itself.</summary>
        private TypeDefinitionHandle? BaseDefinition(EntityHandle handle)
        {
            if (handle.IsNil) return null;
            if (handle.Kind == HandleKind.TypeDefinition) return (TypeDefinitionHandle)handle;
            if (handle.Kind == HandleKind.TypeSpecification
                && GenericInstance(md, md.GetTypeSpecification((TypeSpecificationHandle)handle).Signature, default) is { Generic.Kind: HandleKind.TypeDefinition } instance)
                return (TypeDefinitionHandle)instance.Generic;
            return null;
        }

        /// <summary>A resolved game type named from plugin metadata (TypeRef, or generic instantiation of one).</summary>
        private (Target Target, string Scope)? GameType(EntityHandle handle)
        {
            if (handle.IsNil) return null;
            var arguments = ImmutableArray<string>.Empty;
            if (handle.Kind == HandleKind.TypeSpecification)
            {
                if (GenericInstance(md, md.GetTypeSpecification((TypeSpecificationHandle)handle).Signature, default) is not { } instance) return null;
                handle = instance.Generic;
                arguments = instance.Arguments;
            }
            if (handle.Kind != HandleKind.TypeReference || !_resolved.TryGetValue((TypeReferenceHandle)handle, out var target)) return null;
            return (target with { Context = arguments }, Names.ScopeAssembly(md, (TypeReferenceHandle)handle)!);
        }

        /// <summary>"Declaring type::name" of an explicit implementation's declaration, for game members.</summary>
        private static string? ExplicitKey(MetadataReader md, EntityHandle declaration)
        {
            if (declaration.Kind == HandleKind.MethodDefinition)
            {
                var definition = md.GetMethodDefinition((MethodDefinitionHandle)declaration);
                return Names.Of(md, definition.GetDeclaringType()) + "::" + md.GetString(definition.Name);
            }
            if (declaration.Kind != HandleKind.MemberReference) return null;
            var reference = md.GetMemberReference((MemberReferenceHandle)declaration);
            string? parent = reference.Parent.Kind switch
            {
                HandleKind.TypeReference => Names.Of(md, (TypeReferenceHandle)reference.Parent),
                HandleKind.TypeSpecification => GenericInstance(md, md.GetTypeSpecification((TypeSpecificationHandle)reference.Parent).Signature, default) is { Generic.Kind: HandleKind.TypeReference } i
                    ? Names.Of(md, (TypeReferenceHandle)i.Generic) : null,
                _ => null
            };
            return parent is null ? null : parent + "::" + md.GetString(reference.Name);
        }

        private static string Key(MetadataReader reader, MethodDefinition method, ImmutableArray<string> context) =>
            reader.GetString(method.Name) + "|" + Names.Method(method.DecodeSignature(SignatureNames.Instance, context));

        /// <summary>Decodes a GENERICINST type-spec blob: the generic type handle and its (canonical) arguments.</summary>
        private static (EntityHandle Generic, ImmutableArray<string> Arguments)? GenericInstance(MetadataReader reader, BlobHandle blob, ImmutableArray<string> context)
        {
            var signature = reader.GetBlobReader(blob);
            if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance) return null;
            signature.ReadByte(); // CLASS or VALUETYPE
            var generic = signature.ReadTypeHandle();
            var count = signature.ReadCompressedInteger();
            var decoder = new SignatureDecoder<string, ImmutableArray<string>>(SignatureNames.Instance, reader, context);
            var arguments = ImmutableArray.CreateBuilder<string>(count);
            for (var i = 0; i < count; i++) arguments.Add(decoder.DecodeType(ref signature));
            return (generic, arguments.MoveToImmutable());
        }

        // ---- reporting --------------------------------------------------------------------------------------

        private void ReadBodies()
        {
            foreach (var handle in md.MethodDefinitions)
            {
                var method = md.GetMethodDefinition(handle);
                if (method.RelativeVirtualAddress == 0) continue;
                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
                _bodies.Add((handle, Names.Of(md, method.GetDeclaringType()) + "::" + md.GetString(method.Name), il));
                if (!IlMemberUses.TryRead(il, out var instructions, out _, out _))
                {
                    _unreadableBodies.Add(il);
                    continue;
                }
                foreach (var instruction in instructions)
                {
                    if (!instruction.UsesMemberToken) continue;
                    AddUse(instruction.Operand, instruction.OpCode);
                    var operand = MetadataTokens.EntityHandle(instruction.Operand);
                    if (operand.Kind == HandleKind.MethodSpecification)
                        AddUse(MetadataTokens.GetToken(md.GetMethodSpecification((MethodSpecificationHandle)operand).Method), instruction.OpCode);
                }
            }
        }

        private void AddUse(int token, OpCode code)
        {
            if (!_tokenUses.TryGetValue(token, out var list)) _tokenUses[token] = list = [];
            list.Add(code);
        }

        /// <summary>Plugin methods whose IL mentions the token (a byte scan, like the toolkit: good enough for a hint).</summary>
        private List<string> UsedBy(int token)
        {
            byte b0 = (byte)token, b1 = (byte)(token >> 8), b2 = (byte)(token >> 16), b3 = (byte)(token >> 24);
            var users = new List<string>();
            foreach (var (_, name, il) in _bodies)
                for (var i = 0; i + 3 < il.Length; i++)
                    if (il[i] == b0 && il[i + 1] == b1 && il[i + 2] == b2 && il[i + 3] == b3)
                    {
                        if (!users.Contains(name)) users.Add(name);
                        break;
                    }
            return users;
        }

        private void Problem(ProblemKind kind, string assembly, string target, string detail, IReadOnlyList<string> usedBy) =>
            _report.Problems.Add(new CompatProblem(kind, assembly, target, detail, usedBy));
    }
}

internal enum ArgKind { Unknown, ValueType, ReferenceType, GenericParameter }

/// <summary>A decoded type argument: the plugin handle of a plain type, whether it is a value type, and its canonical name.</summary>
internal readonly record struct Arg(EntityHandle Handle, ArgKind Kind, string Text, ImmutableArray<Arg> Arguments = default);

/// <summary>Decodes plugin signatures, recording every generic instantiation (also nested ones) it meets.</summary>
internal sealed class InstantiationRecorder : ISignatureTypeProvider<Arg, ImmutableArray<string>>
{
    public List<(EntityHandle Generic, ImmutableArray<Arg> Arguments)> Instances { get; } = [];

    public Arg GetPrimitiveType(PrimitiveTypeCode typeCode) => new(default,
        typeCode is PrimitiveTypeCode.Object or PrimitiveTypeCode.String ? ArgKind.ReferenceType
        : typeCode is PrimitiveTypeCode.Void or PrimitiveTypeCode.TypedReference ? ArgKind.Unknown : ArgKind.ValueType,
        SignatureNames.Instance.GetPrimitiveType(typeCode));
    public Arg GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        new(handle, Kind(rawTypeKind), Names.Of(reader, handle));
    public Arg GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
        new(handle, Kind(rawTypeKind), Names.Of(reader, handle));
    public Arg GetTypeFromSpecification(MetadataReader reader, ImmutableArray<string> genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    public Arg GetSZArrayType(Arg elementType) => new(default, ArgKind.ReferenceType, elementType.Text + "[]");
    public Arg GetArrayType(Arg elementType, ArrayShape shape) =>
        new(default, ArgKind.ReferenceType, elementType.Text + "[" + new string(',', Math.Max(0, shape.Rank - 1)) + "]");
    public Arg GetByReferenceType(Arg elementType) => new(default, ArgKind.Unknown, elementType.Text + "&");
    public Arg GetPointerType(Arg elementType) => new(default, ArgKind.Unknown, elementType.Text + "*");
    public Arg GetPinnedType(Arg elementType) => elementType with { Text = elementType.Text + " pinned" };
    public Arg GetModifiedType(Arg modifier, Arg unmodifiedType, bool isRequired) =>
        unmodifiedType with { Text = unmodifiedType.Text + (isRequired ? " modreq(" : " modopt(") + modifier.Text + ")" };
    public Arg GetGenericInstantiation(Arg genericType, ImmutableArray<Arg> typeArguments)
    {
        Instances.Add((genericType.Handle, typeArguments));
        return new(genericType.Handle, genericType.Kind, genericType.Text + "<" + string.Join(",", typeArguments.Select(a => a.Text)) + ">", typeArguments);
    }
    // A generic parameter of the plugin's own: proven only through the constraints of every plugin parameter it may be.
    public Arg GetGenericTypeParameter(ImmutableArray<string> genericContext, int index) => new(default, ArgKind.GenericParameter, "!" + index);
    public Arg GetGenericMethodParameter(ImmutableArray<string> genericContext, int index) => new(default, ArgKind.GenericParameter, "!!" + index);
    public Arg GetFunctionPointerType(MethodSignature<Arg> signature) => new(default, ArgKind.Unknown, "method");

    private static ArgKind Kind(byte rawTypeKind) => rawTypeKind switch
    {
        (byte)SignatureTypeKind.ValueType => ArgKind.ValueType,
        (byte)SignatureTypeKind.Class => ArgKind.ReferenceType,
        _ => ArgKind.Unknown
    };
}
