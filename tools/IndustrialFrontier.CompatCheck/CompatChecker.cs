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
    /// <summary>First-party assemblies the plugin references, found beside it: resolved, but not game members to verify.</summary>
    public List<string> FirstParty { get; } = [];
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

    /// <summary>
    /// Our own assemblies that ship beside the plugin. A checked DLL may reference them (the Dev LedgerDriver references
    /// the plugin and Core). They are read beside the checked DLL so the game types their types derive from or implement
    /// can be followed, but their own members are not game members and are not verified. One that is referenced but
    /// not beside the checked DLL is a missing assembly. A game build assembly of the same name is always the game's.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultFirstParty = ["IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.Core"];

    private readonly HashSet<string> _firstParty;

    public CompatChecker(string gameDir, IEnumerable<string>? firstParty = null)
    {
        if (!Directory.Exists(gameDir)) throw new DirectoryNotFoundException("Game build folder not found: " + gameDir);
        _game = new GameBuild(gameDir);
        _firstParty = new HashSet<string>(firstParty ?? DefaultFirstParty, StringComparer.OrdinalIgnoreCase);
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
        using var run = new Run(this, pe, md, dir);
        return run.Execute(label);
    }

    private readonly record struct Target(GameAssembly Asm, TypeDefinitionHandle Handle, ImmutableArray<string> Context)
    {
        public string Name => Names.Of(Asm.Md, Handle);
        public TypeDefinition Definition => Asm.Md.GetTypeDefinition(Handle);
    }

    private enum Stop { None, Root, Framework, Unavailable }

    private readonly record struct Chain(List<Target> Levels, Stop Stop, string StopName);

    private enum Lookup { Found, Mismatch, Missing, Unverifiable }

    private sealed class Run(CompatChecker owner, PEReader pe, MetadataReader md, string pluginDir) : IDisposable
    {
        private readonly GameBuild _game = owner._game;
        // First-party assemblies read beside the checked DLL (null: not there, or not a managed assembly of that name).
        private readonly Dictionary<string, GameAssembly?> _firstParty = new(StringComparer.OrdinalIgnoreCase);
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
                else if (IsFirstPartyName(name))
                {
                    if (FirstParty(name) is null)
                        Problem(ProblemKind.MissingAssembly, name, name, File.Exists(Path.Combine(pluginDir, name + ".dll"))
                            ? "the first-party " + name + ".dll beside the plugin is not a managed assembly of that name"
                            : "first-party assembly not beside the plugin", []);
                    else if (!_report.FirstParty.Contains(name)) _report.FirstParty.Add(name);
                }
                else if (!IsFramework(name) && !File.Exists(Path.Combine(pluginDir, name + ".dll")))
                {
                    Problem(ProblemKind.MissingAssembly, name, name, "not in the game build, the framework or beside the plugin", []);
                }
            }
        }

        /// <summary>A first-party name the game build does not claim (a game assembly is always checked as the game's).</summary>
        private bool IsFirstPartyName(string name) => owner._firstParty.Contains(name) && !_game.Has(name) && !IsFramework(name);

        /// <summary>A first-party assembly read from beside the checked DLL, or null when it is not there.</summary>
        private GameAssembly? FirstParty(string name)
        {
            if (!IsFirstPartyName(name)) return null;
            if (_firstParty.TryGetValue(name, out var cached)) return cached;
            var path = Path.Combine(pluginDir, name + ".dll");
            GameAssembly? assembly = null;
            if (File.Exists(path))
            {
                try { assembly = GameAssembly.TryOpen(path); }
                catch (IOException) { assembly = null; }
                if (assembly is not null && !string.Equals(assembly.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    assembly.Dispose();
                    assembly = null;
                }
            }
            _firstParty[name] = assembly;
            return assembly;
        }

        /// <summary>A plugin TypeRef into a first-party assembly, resolved there (to follow its game base types and interfaces).</summary>
        private Target? FirstPartyType(EntityHandle handle)
        {
            if (handle.Kind != HandleKind.TypeReference) return null;
            var typeRef = (TypeReferenceHandle)handle;
            var scope = Names.ScopeAssembly(md, typeRef);
            if (scope is null || FirstParty(scope) is null) return null;
            return Resolve(scope, Names.Of(md, typeRef), default).Target;
        }

        public void Dispose()
        {
            foreach (var assembly in _firstParty.Values) assembly?.Dispose();
            _firstParty.Clear();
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

        /// <summary>
        /// Finds a type by full name in a game assembly, following type forwarders. A first-party assembly beside the
        /// checked DLL (never one the game build has) is searched too, so base chains can pass through our own types.
        /// Plugin TypeRefs into first-party assemblies are never in _resolved, so their members are not verified.
        /// </summary>
        private (Target? Target, string? MissingAssembly) Resolve(string assembly, string fullName, ImmutableArray<string> context, int depth = 0)
        {
            var asm = _game.Get(assembly) ?? FirstParty(assembly);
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
                //   overrides     keys a plugin level overrides with a body (not newslot), with no newslot re-declaration of
                //                 the key in a more basic plugin level (that would start a new slot, hiding the game's). The
                //                 most derived declaration that still overrides the game slot decides: an abstract
                //                 re-declaration does not count. Only these satisfy an abstract member of a game base class.
                //   slots         public virtuals (abstract ones too: an abstract class may leave a slot abstract). Only these
                //                 satisfy an interface member by name and signature. A non-virtual method never does.
                //   explicitImpl  explicit implementations (MethodImpl) by "declaring type<args>::name|signature", with
                //                 their plugin bodies.
                var overrides = new HashSet<string>(StringComparer.Ordinal);
                var declarations = new Dictionary<string, List<(int Level, MethodAttributes Attributes)>>(StringComparer.Ordinal);
                var slots = new Dictionary<string, MethodDefinitionHandle>(StringComparer.Ordinal);
                var explicitImpl = new HashSet<string>(StringComparer.Ordinal);
                var explicitBodies = new Dictionary<string, List<MethodDefinitionHandle>>(StringComparer.Ordinal);
                for (var index = 0; index < pluginLevels.Count; index++)
                {
                    var levelType = md.GetTypeDefinition(pluginLevels[index]);
                    foreach (var methodHandle in levelType.GetMethods())
                    {
                        var method = md.GetMethodDefinition(methodHandle);
                        var attributes = method.Attributes;
                        if ((attributes & MethodAttributes.Virtual) == 0) continue;
                        var key = Key(md, method, default);
                        if (!declarations.TryGetValue(key, out var list)) declarations[key] = list = [];
                        list.Add((index, attributes));
                        if ((attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public) slots.TryAdd(key, methodHandle);
                    }
                    foreach (var implHandle in levelType.GetMethodImplementations())
                    {
                        var implementation = md.GetMethodImplementation(implHandle);
                        if (ExplicitKey(md, implementation.MethodDeclaration, default) is not { } k) continue;
                        explicitImpl.Add(k);
                        if (implementation.MethodBody.Kind != HandleKind.MethodDefinition) continue;
                        if (!explicitBodies.TryGetValue(k, out var bodies)) explicitBodies[k] = bodies = [];
                        bodies.Add((MethodDefinitionHandle)implementation.MethodBody);
                    }
                }
                foreach (var (key, list) in declarations)
                {
                    // Levels are listed from this type (0) towards the game base.
                    var deepestNewSlot = list.Where(d => (d.Attributes & MethodAttributes.NewSlot) != 0).Select(d => d.Level).DefaultIfEmpty(-1).Max();
                    var chained = list.Where(d => d.Level > deepestNewSlot && (d.Attributes & MethodAttributes.NewSlot) == 0).OrderBy(d => d.Level).ToList();
                    if (chained.Count > 0 && (chained[0].Attributes & MethodAttributes.Abstract) == 0) overrides.Add(key);
                }

                var chain = gameBase is { } g ? Walk(g.Target) : new Chain([], Stop.None, "");
                // key -> (sealed, generic constraints, overridable by the plugin) of the most derived game declaration.
                var chainVirtuals = new Dictionary<string, (bool Sealed, string Constraints, bool Overridable)>(StringComparer.Ordinal);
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
                        // An internal (or private) virtual cannot be overridden from the plugin: with CheckAccessOnOverride
                        // the type fails to load, without it the override silently does not take part.
                        var overridable = Overridable(attributes, level.Asm);
                        var pluginProvides = overridable && (overrides.Contains(key) || explicitImpl.Contains(TypeLabel(level.Name, level.Context) + "::" + key));
                        if (abstractMethod && !isAbstract && !isInterface && !pluginProvides && !gameOverrides.Contains(key))
                        {
                            var scope = gameBase!.Value.Scope;
                            Problem(ProblemKind.NotImplemented, scope, level.Name + "::" + levelMd.GetString(method.Name),
                                typeName + (overridable ? " does not override abstract " : " cannot override abstract (inaccessible) ") + key, usedBy);
                        }
                        if (!abstractMethod && (attributes & MethodAttributes.NewSlot) == 0) gameOverrides.Add(key);
                        if ((attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public) gameSlots.Add(key);
                        chainVirtuals.TryAdd(key, ((attributes & MethodAttributes.Final) != 0, Constraints(levelMd, method.GetGenericParameters(), level.Context), overridable));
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
                            else if (!overridden.Overridable)
                                Problem(ProblemKind.InaccessibleMember, overrideBase.Scope, overrideBase.Target.Name + "::" + name,
                                    label + " overrides " + key + ", but the game method is no longer accessible to the plugin (internal or private)", usedBy);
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
                    // Explicit overrides of game class methods (MethodImpl; e.g. covariant returns, emitted as newslot plus
                    // a MethodImpl): the overridden method must still be a virtual the plugin may override. A missing one
                    // is reported by the member reference check.
                    foreach (var implHandle in type.GetMethodImplementations())
                    {
                        var declaration = md.GetMethodImplementation(implHandle).MethodDeclaration;
                        if (declaration.Kind != HandleKind.MemberReference) continue;
                        var reference = md.GetMemberReference((MemberReferenceHandle)declaration);
                        if (ParentTarget(reference.Parent) is not { } parent || (parent.Target.Definition.Attributes & TypeAttributes.Interface) != 0) continue;
                        var name = md.GetString(reference.Name);
                        string signature;
                        try { signature = Names.Method(reference.DecodeMethodSignature(SignatureNames.Instance, default)); }
                        catch (BadImageFormatException) { continue; } // reported by the member reference check
                        if (FindMethod(parent.Target, name, signature) is not { } found) continue;
                        var attributes = found.Asm.Md.GetMethodDefinition(found.Method).Attributes;
                        var label = parent.Name + "::" + name;
                        if ((attributes & MethodAttributes.Virtual) == 0)
                            Problem(ProblemKind.OverrideTargetMissing, parent.Scope, label, typeName + " explicitly overrides it, but it is no longer virtual", usedBy);
                        else if ((attributes & MethodAttributes.Final) != 0)
                            Problem(ProblemKind.OverridesSealed, parent.Scope, label, typeName + " explicitly overrides it, but it is now sealed", usedBy);
                        else if (!Overridable(attributes, found.Asm))
                            Problem(ProblemKind.InaccessibleMember, parent.Scope, label,
                                typeName + " explicitly overrides it, but it is no longer accessible to the plugin (internal or private)", usedBy);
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
                        if (ExplicitKey(provider.Asm.Md, provider.Asm.Md.GetMethodImplementation(implHandle).MethodDeclaration, provider.Context) is { } k) gameExplicit.Add(k);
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
                        // Explicit implementations match by declaring type (with its type arguments), name and signature.
                        var implKey = TypeLabel(iface.Target.Name, iface.Target.Context) + "::" + key;
                        var constraints = Constraints(ifaceMd, method.GetGenericParameters(), iface.Target.Context);
                        // The runtime prefers an explicit implementation, then a public virtual with the same name and signature.
                        if (explicitBodies.TryGetValue(implKey, out var bodies))
                        {
                            if (bodies.Any(b => Constraints(md, md.GetMethodDefinition(b).GetGenericParameters(), default) != constraints))
                                Problem(ProblemKind.ConstraintMismatch, iface.Scope, label,
                                    typeName + " implements " + key + " explicitly, but the interface method's generic constraints changed", usedBy);
                            continue;
                        }
                        if (explicitImpl.Contains(implKey) || gameExplicit.Contains(implKey)) continue;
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
        /// Every generic instantiation in plugin metadata (base types, interfaces, constraints, signatures, locals and
        /// IL tokens, each decoded in the scope of the plugin type or method that owns it):
        ///   a game generic type or method: each argument must provably satisfy the game parameter's current
        ///     constraints (the plugin does not record the constraints it was compiled against);
        ///   a plugin generic type or method with an argument that involves a game type: the game type may have
        ///     changed, so the argument must provably satisfy the plugin's own constraints.
        /// Also every game type a signature names as a class or a struct: that kind must still match the game type.
        /// Anything that cannot be decoded or proven is a break.
        /// </summary>
        private void CheckInstantiations()
        {
            var recorder = new InstantiationRecorder(md);
            var methodSpecs = new List<(MethodSpecificationHandle Spec, ImmutableArray<Arg> Arguments)>();
            var seen = new HashSet<EntityHandle>();
            var undecodable = new HashSet<string>(StringComparer.Ordinal);

            void Undecodable(EntityHandle what)
            {
                var text = "token 0x" + MetadataTokens.GetToken(what).ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
                if (undecodable.Add(text))
                    Problem(ProblemKind.ConstraintMismatch, _pluginName, text,
                        "a signature could not be decoded, so the generic constraints and class/struct kinds in it cannot be checked", []);
            }
            void Decode(EntityHandle owner, EntityHandle what, Action action, bool instances = true)
            {
                recorder.Owner = owner;
                recorder.RecordInstances = instances;
                try { action(); }
                catch (Exception ex) when (ex is BadImageFormatException or ArgumentException or InvalidOperationException) { Undecodable(what); }
                finally { recorder.RecordInstances = true; }
            }
            void Token(EntityHandle handle, EntityHandle owner)
            {
                if (handle.IsNil) return;
                seen.Add(handle);
                try
                {
                    switch (handle.Kind)
                    {
                        case HandleKind.TypeSpecification:
                            Decode(owner, handle, () => md.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(recorder, default));
                            break;
                        case HandleKind.MemberReference:
                        {
                            var reference = md.GetMemberReference((MemberReferenceHandle)handle);
                            Token(reference.Parent, owner);
                            // The signature repeats the callee's declaration (its !n and !!n are the callee's parameters,
                            // already matched by the signature check): only the class/struct kinds it names are recorded.
                            Decode(owner, handle, () =>
                            {
                                if (reference.GetKind() == MemberReferenceKind.Field) reference.DecodeFieldSignature(recorder, default);
                                else reference.DecodeMethodSignature(recorder, default);
                            }, instances: false);
                            break;
                        }
                        case HandleKind.MethodSpecification:
                        {
                            var spec = md.GetMethodSpecification((MethodSpecificationHandle)handle);
                            Token(spec.Method, owner);
                            Decode(owner, handle, () => methodSpecs.Add(((MethodSpecificationHandle)handle, spec.DecodeSignature(recorder, default))));
                            break;
                        }
                        case HandleKind.StandaloneSignature:
                        {
                            var signature = md.GetStandaloneSignature((StandaloneSignatureHandle)handle);
                            Decode(owner, handle, () =>
                            {
                                if (signature.GetKind() == StandaloneSignatureKind.Method) signature.DecodeMethodSignature(recorder, default);
                                else signature.DecodeLocalSignature(recorder, default);
                            });
                            break;
                        }
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or ArgumentException or InvalidOperationException) { Undecodable(handle); }
            }
            void Constraints(GenericParameterHandleCollection parameters, EntityHandle owner)
            {
                foreach (var p in parameters)
                    foreach (var c in md.GetGenericParameter(p).GetConstraints())
                        Token(md.GetGenericParameterConstraint(c).Type, owner);
            }

            foreach (var typeHandle in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(typeHandle);
                Token(type.BaseType, typeHandle);
                foreach (var i in type.GetInterfaceImplementations()) Token(md.GetInterfaceImplementation(i).Interface, typeHandle);
                Constraints(type.GetGenericParameters(), typeHandle);
                foreach (var fieldHandle in type.GetFields())
                {
                    var field = md.GetFieldDefinition(fieldHandle);
                    Decode(typeHandle, fieldHandle, () => field.DecodeSignature(recorder, default));
                }
                foreach (var implHandle in type.GetMethodImplementations())
                {
                    var implementation = md.GetMethodImplementation(implHandle);
                    Token(implementation.MethodDeclaration, typeHandle);
                    Token(implementation.MethodBody, typeHandle);
                }
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = md.GetMethodDefinition(methodHandle);
                    Decode(methodHandle, methodHandle, () => method.DecodeSignature(recorder, default));
                    Constraints(method.GetGenericParameters(), methodHandle);
                    if (method.RelativeVirtualAddress == 0) continue;
                    var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                    Token(body.LocalSignature, methodHandle);
                    // Unreadable IL: its tokens are decoded below without an owner (every plugin parameter must qualify).
                    if (!IlMemberUses.TryRead(body.GetILBytes() ?? [], out var instructions, out _, out _)) continue;
                    foreach (var instruction in instructions)
                    {
                        if (!instruction.UsesMemberToken && instruction.OpCode.OperandType is not (OperandType.InlineType or OperandType.InlineSig)) continue;
                        EntityHandle operand;
                        try { operand = MetadataTokens.EntityHandle(instruction.Operand); }
                        catch (ArgumentException) { Undecodable(methodHandle); continue; }
                        Token(operand, methodHandle);
                    }
                }
            }
            // Whatever no owner reached (custom attributes, unreadable IL...): decoded without an owner.
            var tables = new (TableIndex Table, Func<int, EntityHandle> Handle)[]
            {
                (TableIndex.TypeSpec, row => MetadataTokens.TypeSpecificationHandle(row)),
                (TableIndex.MethodSpec, row => MetadataTokens.MethodSpecificationHandle(row)),
                (TableIndex.StandAloneSig, row => MetadataTokens.StandaloneSignatureHandle(row)),
                (TableIndex.MemberRef, row => MetadataTokens.MemberReferenceHandle(row)),
            };
            foreach (var (table, handleOf) in tables)
                for (var row = 1; row <= md.GetTableRowCount(table); row++)
                    if (!seen.Contains(handleOf(row))) Token(handleOf(row), default);

            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (generic, arguments) in recorder.Instances)
            {
                try
                {
                    var context = arguments.Select(a => a.Text).ToImmutableArray();
                    if (generic.Kind == HandleKind.TypeReference && _resolved.TryGetValue((TypeReferenceHandle)generic, out var target))
                    {
                        var scope = Names.ScopeAssembly(md, (TypeReferenceHandle)generic)!;
                        CheckArguments(target.Asm.Md, target.Definition.GetGenericParameters(), context, default, arguments, scope, target.Name, reported);
                    }
                    else if (generic.Kind == HandleKind.TypeDefinition && arguments.Any(a => ReachesGame(a)))
                    {
                        var definition = (TypeDefinitionHandle)generic;
                        CheckArguments(md, md.GetTypeDefinition(definition).GetGenericParameters(), context, default, arguments, GameScope(arguments), Names.Of(md, definition), reported);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Undecodable(generic); }
            }

            foreach (var (specHandle, arguments) in methodSpecs)
            {
                try
                {
                    var spec = md.GetMethodSpecification(specHandle);
                    if (spec.Method.Kind == HandleKind.MethodDefinition)
                    {
                        if (!arguments.Any(a => ReachesGame(a))) continue;
                        var method = md.GetMethodDefinition((MethodDefinitionHandle)spec.Method);
                        CheckArguments(md, method.GetGenericParameters(), default, MethodContext(arguments), arguments, GameScope(arguments),
                            Names.Of(md, method.GetDeclaringType()) + "::" + md.GetString(method.Name), reported);
                        continue;
                    }
                    if (spec.Method.Kind != HandleKind.MemberReference) continue;
                    var reference = md.GetMemberReference((MemberReferenceHandle)spec.Method);
                    var name = md.GetString(reference.Name);
                    var signature = Names.Method(reference.DecodeMethodSignature(SignatureNames.Instance, default));
                    // The parent's own type arguments (for a method on a generic instantiation) substitute !n in constraints.
                    var instance = reference.Parent.Kind == HandleKind.TypeSpecification
                        ? GenericInstance(md, md.GetTypeSpecification((TypeSpecificationHandle)reference.Parent).Signature, default) : null;
                    var typeContext = instance?.Arguments ?? ImmutableArray<string>.Empty;
                    if (ParentTarget(reference.Parent) is { } parent)
                    {
                        if (FindMethod(parent.Target, name, signature) is not { } found) continue; // reported as a missing member
                        CheckArguments(found.Asm.Md, found.Asm.Md.GetMethodDefinition(found.Method).GetGenericParameters(), typeContext, MethodContext(arguments), arguments,
                            parent.Scope, parent.Name + "::" + name, reported);
                        continue;
                    }
                    var pluginType = reference.Parent.Kind == HandleKind.TypeDefinition ? (TypeDefinitionHandle)reference.Parent
                        : instance is { Generic.Kind: HandleKind.TypeDefinition } i ? (TypeDefinitionHandle)i.Generic : default;
                    if (pluginType.IsNil || !arguments.Any(a => ReachesGame(a))) continue;
                    var match = md.GetTypeDefinition(pluginType).GetMethods().Select(md.GetMethodDefinition)
                        .Where(m => md.GetString(m.Name) == name && Names.Method(m.DecodeSignature(SignatureNames.Instance, default)) == signature).ToList();
                    if (match.Count != 1)
                    {
                        Undecodable(specHandle);
                        continue;
                    }
                    CheckArguments(md, match[0].GetGenericParameters(), typeContext, MethodContext(arguments), arguments, GameScope(arguments), Names.Of(md, pluginType) + "::" + name, reported);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Undecodable(specHandle); }
            }

            // Class vs struct: a signature encodes the kind of every type it names, and the runtime refuses a mismatch.
            var kinds = new HashSet<(TypeReferenceHandle, bool)>();
            foreach (var (typeRef, rawKind) in recorder.Kinds)
            {
                if (rawKind is not ((byte)SignatureTypeKind.Class or (byte)SignatureTypeKind.ValueType)) continue;
                var usedAsValue = rawKind == (byte)SignatureTypeKind.ValueType;
                if (!_resolved.TryGetValue(typeRef, out var target) || !kinds.Add((typeRef, usedAsValue))) continue;
                if (IsValueType(target) == usedAsValue) continue;
                Problem(ProblemKind.SignatureMismatch, Names.ScopeAssembly(md, typeRef)!, target.Name,
                    "the plugin uses it as a " + (usedAsValue ? "struct" : "class") + ", but the game type is now a " + (usedAsValue ? "class" : "struct"),
                    UsedBy(MetadataTokens.GetToken(typeRef)));
            }
        }

        private static bool IsValueType(Target target)
        {
            var baseType = target.Definition.BaseType;
            if (baseType.IsNil) return false;
            var name = TypeText(target.Asm.Md, baseType, default);
            return name == "System.ValueType" || (name == "System.Enum" && target.Name != "System.Enum");
        }

        /// <summary>Whether a decoded argument names a resolved game type, itself or in its type arguments.</summary>
        private bool InvolvesGame(Arg argument) =>
            argument.Kind != ArgKind.GenericParameter
            && ((argument.Handle.Kind == HandleKind.TypeReference && _resolved.ContainsKey((TypeReferenceHandle)argument.Handle))
                || (!argument.Arguments.IsDefaultOrEmpty && argument.Arguments.Any(InvolvesGame)));

        private static ImmutableArray<string> MethodContext(ImmutableArray<Arg> arguments) => arguments.Select(a => a.Text).ToImmutableArray();

        /// <summary>
        /// Whether a game change can affect the argument: it names a game type, or a plugin type whose base types or
        /// interfaces reach one, or is a plugin type parameter whose constraints do (or whose owner is not known).
        /// Only arguments that cannot reach the game are left to the compiler's original check.
        /// </summary>
        private bool ReachesGame(Arg argument, int depth = 0)
        {
            if (depth > 32) return true;
            if (argument.Kind == ArgKind.GenericParameter)
            {
                var method = argument.Text.StartsWith("!!", StringComparison.Ordinal);
                if (!int.TryParse(argument.Text.AsSpan(method ? 2 : 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                    return true;
                GenericParameterHandleCollection parameters;
                if (method && argument.Handle.Kind == HandleKind.MethodDefinition) parameters = md.GetMethodDefinition((MethodDefinitionHandle)argument.Handle).GetGenericParameters();
                else if (!method && argument.Handle.Kind == HandleKind.TypeDefinition) parameters = md.GetTypeDefinition((TypeDefinitionHandle)argument.Handle).GetGenericParameters();
                else return true;
                if (index >= parameters.Count) return true;
                return md.GetGenericParameter(parameters[index]).GetConstraints()
                    .Any(c => ReachesGame(ArgOf(md.GetGenericParameterConstraint(c).Type), depth + 1));
            }
            if (InvolvesGame(argument)) return true;
            if (!argument.Arguments.IsDefaultOrEmpty && argument.Arguments.Any(a => ReachesGame(a, depth + 1))) return true;
            // A first-party type (or an unreadable one): its bases may be game types, so a game change can matter.
            if (argument.Handle.Kind == HandleKind.TypeReference && Names.ScopeAssembly(md, (TypeReferenceHandle)argument.Handle) is { } scope
                && IsFirstPartyName(scope)) return true;
            if (argument.Handle.Kind != HandleKind.TypeDefinition) return false;
            var type = md.GetTypeDefinition((TypeDefinitionHandle)argument.Handle);
            if (!type.BaseType.IsNil && (GameType(type.BaseType) is not null || ReachesGame(ArgOf(type.BaseType), depth + 1))) return true;
            foreach (var i in type.GetInterfaceImplementations())
            {
                var iface = md.GetInterfaceImplementation(i).Interface;
                if (GameType(iface) is not null || ReachesGame(ArgOf(iface), depth + 1)) return true;
            }
            return false;
        }

        /// <summary>The game assembly of the first game type the arguments name (the assembly whose change matters).</summary>
        private string GameScope(ImmutableArray<Arg> arguments)
        {
            foreach (var argument in arguments)
            {
                if (argument.Kind == ArgKind.GenericParameter) continue;
                if (argument.Handle.Kind == HandleKind.TypeReference && _resolved.ContainsKey((TypeReferenceHandle)argument.Handle))
                    return Names.ScopeAssembly(md, (TypeReferenceHandle)argument.Handle)!;
                if (!argument.Arguments.IsDefaultOrEmpty && argument.Arguments.Any(InvolvesGame)) return GameScope(argument.Arguments);
                // A plugin type: the game assembly of its first game base type or interface.
                var type = argument.Handle.Kind == HandleKind.TypeDefinition ? (TypeDefinitionHandle?)argument.Handle : null;
                for (var depth = 0; type is { } t && depth < 64; depth++)
                {
                    var definition = md.GetTypeDefinition(t);
                    if (GameType(definition.BaseType) is { } gameBase) return gameBase.Scope;
                    foreach (var i in definition.GetInterfaceImplementations())
                        if (GameType(md.GetInterfaceImplementation(i).Interface) is { } gameInterface) return gameInterface.Scope;
                    type = BaseDefinition(definition.BaseType);
                }
            }
            return _pluginName;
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

        private void CheckArguments(MetadataReader reader, GenericParameterHandleCollection parameters, ImmutableArray<string> typeContext,
            ImmutableArray<string> methodContext, ImmutableArray<Arg> arguments, string scope, string label, HashSet<string> reported)
        {
            var index = 0;
            foreach (var parameterHandle in parameters)
            {
                if (index >= arguments.Length) break;
                var argument = arguments[index++];
                var parameter = reader.GetGenericParameter(parameterHandle);
                if (Satisfies(reader, parameter, typeContext, methodContext, argument) is not { } why) continue;
                var detail = "type argument " + argument.Text + " for " + reader.GetString(parameter.Name) + ": " + why;
                if (reported.Add(label + "|" + detail))
                    Problem(ProblemKind.ConstraintMismatch, scope, label, detail, []);
            }
        }

        /// <summary>Null when the argument provably satisfies the parameter's constraints, otherwise why not.</summary>
        private string? Satisfies(MetadataReader reader, GenericParameter parameter, ImmutableArray<string> typeContext, ImmutableArray<string> methodContext, Arg argument)
        {
            var flags = parameter.Attributes & GenericParameterAttributes.SpecialConstraintMask & ~(GenericParameterAttributes)0x20; // allows ref struct is no restriction
            var constraints = parameter.GetConstraints()
                .Select(c => ConstraintText(TypeText(reader, reader.GetGenericParameterConstraint(c).Type, typeContext), methodContext)).ToList();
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
        /// A constraint's text with the method's own type arguments substituted for !!n. C#'s "unmanaged" constraint
        /// (System.ValueType modreq(UnmanagedType)) is a ValueType constraint to the runtime, which ignores the modreq.
        /// </summary>
        private static string ConstraintText(string text, ImmutableArray<string> methodContext)
        {
            if (text == "System.ValueType modreq(System.Runtime.InteropServices.UnmanagedType)") return "System.ValueType";
            if (methodContext.IsDefaultOrEmpty) return text;
            return System.Text.RegularExpressions.Regex.Replace(text, @"!!(\d+)", m =>
                int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var i) && i < methodContext.Length
                    ? methodContext[i] : m.Value);
        }

        /// <summary>
        /// A plugin generic parameter as the argument: its own constraints must imply the game's. The parameter is the
        /// one of the plugin type or method that owns the instantiation; when the owner is not known, every plugin
        /// parameter of that kind and position must qualify.
        /// </summary>
        private string? PluginParameterSatisfies(Arg argument, GenericParameterAttributes flags, List<string> constraints)
        {
            var method = argument.Text.StartsWith("!!", StringComparison.Ordinal);
            if (!int.TryParse(argument.Text.AsSpan(method ? 2 : 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                return "plugin type parameter " + argument.Text + " cannot be checked";
            IEnumerable<GenericParameterHandle> candidates = argument.Handle.Kind switch
            {
                HandleKind.MethodDefinition when method => md.GetMethodDefinition((MethodDefinitionHandle)argument.Handle).GetGenericParameters(),
                HandleKind.TypeDefinition when !method => md.GetTypeDefinition((TypeDefinitionHandle)argument.Handle).GetGenericParameters(),
                _ => Enumerable.Range(1, md.GetTableRowCount(TableIndex.GenericParam)).Select(MetadataTokens.GenericParameterHandle)
                    .Where(h => (md.GetGenericParameter(h).Parent.Kind == HandleKind.MethodDefinition) == method)
            };
            var count = 0;
            foreach (var handle in candidates)
            {
                var candidate = md.GetGenericParameter(handle);
                if (candidate.Index != index) continue;
                count++;
                var has = candidate.Attributes;
                var types = candidate.GetConstraints().Select(c => ArgOf(md.GetGenericParameterConstraint(c).Type)).ToList();
                var isStruct = (has & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
                var isClass = (has & GenericParameterAttributes.ReferenceTypeConstraint) != 0 || types.Any(IsClass);
                if ((flags & GenericParameterAttributes.ReferenceTypeConstraint) != 0 && !isClass)
                    return "plugin type parameter " + argument.Text + " is not constrained to a reference type";
                if ((flags & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0 && !isStruct)
                    return "plugin type parameter " + argument.Text + " is not constrained to a value type";
                if ((flags & GenericParameterAttributes.DefaultConstructorConstraint) != 0 && !isStruct && (has & GenericParameterAttributes.DefaultConstructorConstraint) == 0)
                    return "plugin type parameter " + argument.Text + " has no new() constraint";
                foreach (var constraint in constraints)
                    if (constraint != "System.Object" && !(constraint == "System.ValueType" && isStruct)
                        && !types.Any(t => t.Kind != ArgKind.GenericParameter && (t.Text == constraint || Hierarchy(t).Contains(constraint))))
                        return "plugin type parameter " + argument.Text + " is not constrained to " + constraint;
            }
            return count == 0 ? "plugin type parameter " + argument.Text + " could not be found" : null;
        }

        /// <summary>A constraint type of a plugin generic parameter, as an argument (for its hierarchy).</summary>
        private Arg ArgOf(EntityHandle handle)
        {
            try
            {
                return handle.Kind switch
                {
                    HandleKind.TypeDefinition => new Arg(handle, ArgKind.Unknown, Names.Of(md, (TypeDefinitionHandle)handle)),
                    HandleKind.TypeReference => new Arg(handle, ArgKind.Unknown, Names.Of(md, (TypeReferenceHandle)handle)),
                    HandleKind.TypeSpecification => md.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(new InstantiationRecorder(md), default),
                    _ => new Arg(default, ArgKind.Unknown, "?")
                };
            }
            catch (BadImageFormatException) { return new Arg(default, ArgKind.Unknown, "?"); }
        }

        /// <summary>Whether a constraint type is provably a class (so the parameter is a reference type).</summary>
        private bool IsClass(Arg type)
        {
            if (type.Kind == ArgKind.GenericParameter) return false;
            if (type.Handle.Kind == HandleKind.TypeDefinition)
            {
                var definition = md.GetTypeDefinition((TypeDefinitionHandle)type.Handle);
                if ((definition.Attributes & TypeAttributes.Interface) != 0) return false;
                var baseName = definition.BaseType.IsNil ? "" : TokenText(definition.BaseType);
                return !definition.BaseType.IsNil && baseName is not ("System.ValueType" or "System.Enum");
            }
            if (type.Handle.Kind == HandleKind.TypeReference
                && (_resolved.TryGetValue((TypeReferenceHandle)type.Handle, out var resolved) ? resolved : FirstPartyType(type.Handle)) is { } target)
                return (target.Definition.Attributes & TypeAttributes.Interface) == 0 && !target.Definition.BaseType.IsNil && !IsValueType(target);
            return false;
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
            if (argument.Handle.Kind == HandleKind.TypeReference
                && (_resolved.TryGetValue((TypeReferenceHandle)argument.Handle, out var resolved) ? resolved : FirstPartyType(argument.Handle)) is { } target)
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
                    else if (FirstPartyType(type.BaseType) is { } ownBase) AddGameHierarchy(names, ownBase);
                    return names;
                }
                handle = type.BaseType;
            }
            if (handle.Kind == HandleKind.TypeReference && _resolved.TryGetValue((TypeReferenceHandle)handle, out var target))
                AddGameHierarchy(names, target);
            else if (FirstPartyType(handle) is { } own)
                AddGameHierarchy(names, own);
            return names;
        }

        private void AddGameHierarchy(HashSet<string> names, Target start)
        {
            var chain = Walk(start);
            foreach (var level in chain.Levels)
            {
                var levelMd = level.Asm.Md;
                names.Add(level.Context.IsDefaultOrEmpty ? level.Name : level.Name + "<" + string.Join(",", level.Context) + ">");
                // A first-party level's interfaces were compiled against an older game: a name counts only if it
                // still resolves (in the game, a first-party assembly or the framework).
                var firstPartyLevel = _firstParty.ContainsValue(level.Asm);
                foreach (var i in level.Definition.GetInterfaceImplementations())
                {
                    var iface = levelMd.GetInterfaceImplementation(i).Interface;
                    if (firstPartyLevel && Step(level.Asm, iface, level.Context) is { Next: null, Stop: not (Stop.Framework or Stop.Root) }) continue;
                    names.Add(TypeText(levelMd, iface, level.Context));
                }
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

        /// <summary>
        /// "Declaring type&lt;args&gt;::name|signature" of an explicit implementation's declaration, with the declaring
        /// type's arguments substituted into the signature (as <see cref="Key"/> spells an interface member with the
        /// interface's context). The context substitutes !n inside a game type's own MethodImpl declarations.
        /// </summary>
        private static string? ExplicitKey(MetadataReader md, EntityHandle declaration, ImmutableArray<string> context)
        {
            try
            {
                if (declaration.Kind == HandleKind.MethodDefinition)
                {
                    var definition = md.GetMethodDefinition((MethodDefinitionHandle)declaration);
                    return Names.Of(md, definition.GetDeclaringType()) + "::" + Key(md, definition, default);
                }
                if (declaration.Kind != HandleKind.MemberReference) return null;
                var reference = md.GetMemberReference((MemberReferenceHandle)declaration);
                if (reference.GetKind() != MemberReferenceKind.Method) return null;
                string? parent;
                var arguments = ImmutableArray<string>.Empty;
                switch (reference.Parent.Kind)
                {
                    case HandleKind.TypeReference: parent = Names.Of(md, (TypeReferenceHandle)reference.Parent); break;
                    case HandleKind.TypeDefinition: parent = Names.Of(md, (TypeDefinitionHandle)reference.Parent); break;
                    case HandleKind.TypeSpecification:
                        var instance = GenericInstance(md, md.GetTypeSpecification((TypeSpecificationHandle)reference.Parent).Signature, context);
                        parent = instance switch
                        {
                            { Generic.Kind: HandleKind.TypeReference } i => Names.Of(md, (TypeReferenceHandle)i.Generic),
                            { Generic.Kind: HandleKind.TypeDefinition } i => Names.Of(md, (TypeDefinitionHandle)i.Generic),
                            _ => null
                        };
                        if (instance is { } found) arguments = found.Arguments;
                        break;
                    default: parent = null; break;
                }
                if (parent is null) return null;
                var signature = Names.Method(reference.DecodeMethodSignature(SignatureNames.Instance, arguments));
                return TypeLabel(parent, arguments) + "::" + md.GetString(reference.Name) + "|" + signature;
            }
            catch (BadImageFormatException) { return null; } // unknown: the member then counts as not implemented
        }

        private static string TypeLabel(string name, ImmutableArray<string> arguments) =>
            arguments.IsDefaultOrEmpty ? name : name + "<" + string.Join(",", arguments) + ">";

        /// <summary>Whether a plugin class may override a game virtual with these attributes.</summary>
        private bool Overridable(MethodAttributes attributes, GameAssembly declaring) => (attributes & MethodAttributes.MemberAccessMask) switch
        {
            MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem => true,
            MethodAttributes.Assembly or MethodAttributes.FamANDAssem => declaring.IsFriend(_pluginName, _pluginPublicKey),
            _ => false
        };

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
                for (var i = 0; i < instructions.Count; i++)
                {
                    var instruction = instructions[i];
                    if (!instruction.UsesMemberToken) continue;
                    // "constrained. T call/ldftn M" (a static virtual or abstract interface member) dispatches on T: recorded as
                    // the prefix, so it is not taken for a non-virtual call of M itself.
                    var code = (instruction.OpCode == OpCodes.Call || instruction.OpCode == OpCodes.Ldftn) && i > 0 && instructions[i - 1].OpCode == OpCodes.Constrained
                        ? OpCodes.Constrained : instruction.OpCode;
                    AddUse(instruction.Operand, code);
                    try
                    {
                        var operand = MetadataTokens.EntityHandle(instruction.Operand);
                        if (operand.Kind == HandleKind.MethodSpecification)
                            AddUse(MetadataTokens.GetToken(md.GetMethodSpecification((MethodSpecificationHandle)operand).Method), code);
                    }
                    catch (Exception ex) when (ex is ArgumentException or BadImageFormatException) { _unreadableBodies.Add(il); }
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

/// <summary>A decoded type argument: the plugin handle of a plain type (or the owner of a generic parameter), its kind and canonical name.</summary>
internal readonly record struct Arg(EntityHandle Handle, ArgKind Kind, string Text, ImmutableArray<Arg> Arguments = default);

/// <summary>
/// Decodes plugin signatures, recording every generic instantiation (also nested ones) and the class/struct kind of
/// every type reference it meets. A plugin generic parameter carries its owner in <see cref="Arg.Handle"/>: the type
/// (for !n) or method (for !!n) that declares it, or nil when the owner is not known.
/// </summary>
internal sealed class InstantiationRecorder(MetadataReader md) : ISignatureTypeProvider<Arg, ImmutableArray<string>>
{
    public List<(EntityHandle Generic, ImmutableArray<Arg> Arguments)> Instances { get; } = [];
    public List<(TypeReferenceHandle Type, byte RawKind)> Kinds { get; } = [];
    /// <summary>The plugin type or method whose metadata is being decoded; nil when not known.</summary>
    public EntityHandle Owner { get; set; }
    /// <summary>False while decoding a MemberRef signature: only kinds are recorded then.</summary>
    public bool RecordInstances { get; set; } = true;

    public Arg GetPrimitiveType(PrimitiveTypeCode typeCode) => new(default,
        typeCode is PrimitiveTypeCode.Object or PrimitiveTypeCode.String ? ArgKind.ReferenceType
        : typeCode is PrimitiveTypeCode.Void or PrimitiveTypeCode.TypedReference ? ArgKind.Unknown : ArgKind.ValueType,
        SignatureNames.Instance.GetPrimitiveType(typeCode));
    public Arg GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        new(handle, Kind(rawTypeKind), Names.Of(reader, handle));
    public Arg GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        Kinds.Add((handle, rawTypeKind));
        return new(handle, Kind(rawTypeKind), Names.Of(reader, handle));
    }
    public Arg GetTypeFromSpecification(MetadataReader reader, ImmutableArray<string> genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    public Arg GetSZArrayType(Arg elementType) => new(default, ArgKind.ReferenceType, elementType.Text + "[]");
    public Arg GetArrayType(Arg elementType, ArrayShape shape) =>
        new(default, ArgKind.ReferenceType, elementType.Text + "[" + new string(',', Math.Max(0, shape.Rank - 1)) + "]");
    public Arg GetByReferenceType(Arg elementType) => new(default, ArgKind.Unknown, elementType.Text + "&");
    public Arg GetPointerType(Arg elementType) => new(default, ArgKind.Unknown, elementType.Text + "*");
    // A modified or pinned type is not a plain type or parameter any more: it cannot be proven.
    public Arg GetPinnedType(Arg elementType) => new(default, ArgKind.Unknown, elementType.Text + " pinned");
    public Arg GetModifiedType(Arg modifier, Arg unmodifiedType, bool isRequired) =>
        new(default, ArgKind.Unknown, unmodifiedType.Text + (isRequired ? " modreq(" : " modopt(") + modifier.Text + ")");
    public Arg GetGenericInstantiation(Arg genericType, ImmutableArray<Arg> typeArguments)
    {
        if (RecordInstances) Instances.Add((genericType.Handle, typeArguments));
        return new(genericType.Handle, genericType.Kind, genericType.Text + "<" + string.Join(",", typeArguments.Select(a => a.Text)) + ">", typeArguments);
    }
    // A generic parameter of the plugin's own: proven only through the constraints of the plugin parameter it is.
    public Arg GetGenericTypeParameter(ImmutableArray<string> genericContext, int index) => new(TypeOwner, ArgKind.GenericParameter, "!" + index);
    public Arg GetGenericMethodParameter(ImmutableArray<string> genericContext, int index) =>
        new(Owner.Kind == HandleKind.MethodDefinition ? Owner : default, ArgKind.GenericParameter, "!!" + index);
    public Arg GetFunctionPointerType(MethodSignature<Arg> signature) => new(default, ArgKind.Unknown, "method");

    private EntityHandle TypeOwner => Owner.Kind switch
    {
        HandleKind.MethodDefinition => md.GetMethodDefinition((MethodDefinitionHandle)Owner).GetDeclaringType(),
        HandleKind.TypeDefinition => Owner,
        _ => default
    };

    private static ArgKind Kind(byte rawTypeKind) => rawTypeKind switch
    {
        (byte)SignatureTypeKind.ValueType => ArgKind.ValueType,
        (byte)SignatureTypeKind.Class => ArgKind.ReferenceType,
        _ => ArgKind.Unknown
    };
}
