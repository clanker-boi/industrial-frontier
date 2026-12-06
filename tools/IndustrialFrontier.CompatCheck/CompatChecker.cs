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
    OverrideTargetMissing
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
        private CompatReport _report = null!;
        private string _pluginName = "";

        public CompatReport Execute(string fileName)
        {
            var definition = md.GetAssemblyDefinition();
            _pluginName = md.GetString(definition.Name);
            _report = new CompatReport { Plugin = fileName, PluginVersion = definition.Version.ToString() };
            foreach (var attribute in definition.GetCustomAttributes())
                if (Attributes.TryGetStringArgument(md, attribute, "IgnoresAccessChecksToAttribute", out var name))
                    _ignoresAccessChecksTo.Add(name);
            ReadBodies();
            ClassifyAssemblyReferences();
            CheckTypeReferences();
            CheckMemberReferences();
            CheckPluginTypes();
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
                if (!TypeAccessible(found))
                    Problem(ProblemKind.InaccessibleType, scope!, name, "type is no longer public", UsedBy(MetadataTokens.GetToken(handle)));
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

        private bool TypeAccessible(Target target)
        {
            var md2 = target.Asm.Md;
            var handle = target.Handle;
            while (true)
            {
                var type = md2.GetTypeDefinition(handle);
                var visibility = type.Attributes & TypeAttributes.VisibilityMask;
                var ok = visibility is TypeAttributes.Public or TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem;
                if (!ok && !Friendly(target.Asm)) return false;
                var declaring = type.GetDeclaringType();
                if (declaring.IsNil) return true;
                handle = declaring;
            }
        }

        private bool Friendly(GameAssembly asm) => asm.Friends.Contains(_pluginName) || _ignoresAccessChecksTo.Contains(asm.Name);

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
                var (result, access, declaring, isStatic, candidates, stop) = FindMember(parent.Target, name, isField, signature);
                var token = MetadataTokens.GetToken(handle);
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

        private (Lookup Result, MethodAttributes Access, Target? Declaring, bool IsStatic, List<string> Candidates, string Stop) FindMember(Target start, string name, bool isField, string signature)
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
                                level, (field.Attributes & FieldAttributes.Static) != 0, candidates, "");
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
                                level, (method.Attributes & MethodAttributes.Static) != 0, candidates, "");
                        candidates.Add("method " + found);
                    }
                }
            }
            if (!constructor && chain.Stop == Stop.Unavailable) return (Lookup.Unverifiable, 0, null, false, candidates, chain.StopName);
            return (candidates.Count > 0 ? Lookup.Mismatch : Lookup.Missing, 0, null, false, candidates, chain.StopName);
        }

        // Field and method access masks have the same values.
        private bool MemberAccessible(MethodAttributes access, Target declaring, bool isStatic,
            MemberReferenceHandle reference, bool isField, int argumentCount)
        {
            if (access == MethodAttributes.Public || _ignoresAccessChecksTo.Contains(declaring.Asm.Name)) return true;
            if ((access is MethodAttributes.Assembly or MethodAttributes.FamORAssem) && declaring.Asm.Friends.Contains(_pluginName))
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

                // What the plugin side provides: every method by name+signature, its virtuals, and explicit implementations.
                var provided = new HashSet<string>(StringComparer.Ordinal);
                var virtuals = new HashSet<string>(StringComparer.Ordinal);
                var explicitImpl = new HashSet<string>(StringComparer.Ordinal);
                foreach (var level in pluginLevels)
                {
                    var levelType = md.GetTypeDefinition(level);
                    foreach (var methodHandle in levelType.GetMethods())
                    {
                        var method = md.GetMethodDefinition(methodHandle);
                        var key = Key(md, method, default);
                        provided.Add(key);
                        if ((method.Attributes & MethodAttributes.Virtual) != 0 && (method.Attributes & MethodAttributes.Abstract) == 0 && level != typeHandle)
                            virtuals.Add(key);
                    }
                    foreach (var implHandle in levelType.GetMethodImplementations())
                        if (ExplicitKey(md, md.GetMethodImplementation(implHandle).MethodDeclaration) is { } k) explicitImpl.Add(k);
                }

                var chain = gameBase is { } g ? Walk(g.Target) : new Chain([], Stop.None, "");
                var chainVirtuals = new Dictionary<string, bool>(StringComparer.Ordinal); // key -> sealed (most derived wins)
                var thisVirtuals = new HashSet<string>(StringComparer.Ordinal);
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = md.GetMethodDefinition(methodHandle);
                    if ((method.Attributes & MethodAttributes.Virtual) != 0 && (method.Attributes & MethodAttributes.Abstract) == 0)
                        thisVirtuals.Add(Key(md, method, default));
                }
                foreach (var level in chain.Levels)
                {
                    var levelMd = level.Asm.Md;
                    foreach (var methodHandle in level.Definition.GetMethods())
                    {
                        var method = levelMd.GetMethodDefinition(methodHandle);
                        if ((method.Attributes & MethodAttributes.Virtual) == 0) { provided.Add(Key(levelMd, method, level.Context)); continue; }
                        var key = Key(levelMd, method, level.Context);
                        var abstractMethod = (method.Attributes & MethodAttributes.Abstract) != 0;
                        if (abstractMethod && !isAbstract && !isInterface && !thisVirtuals.Contains(key) && !virtuals.Contains(key)
                            && !explicitImpl.Contains(level.Name + "::" + levelMd.GetString(method.Name)))
                        {
                            var scope = gameBase!.Value.Scope;
                            Problem(ProblemKind.NotImplemented, scope, level.Name + "::" + levelMd.GetString(method.Name),
                                typeName + " does not override abstract " + key, usedBy);
                        }
                        if (!abstractMethod) { virtuals.Add(key); provided.Add(key); }
                        chainVirtuals.TryAdd(key, (method.Attributes & MethodAttributes.Final) != 0);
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
                        if (chainVirtuals.TryGetValue(key, out var isSealed))
                        {
                            if (isSealed) Problem(ProblemKind.OverridesSealed, overrideBase.Scope, overrideBase.Target.Name + "::" + name, label + " overrides it, but it is now sealed", usedBy);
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
                foreach (var provider in chain.Levels.Concat(interfaces.Select(i => i.Target)))
                    foreach (var implHandle in provider.Definition.GetMethodImplementations())
                        if (ExplicitKey(provider.Asm.Md, provider.Asm.Md.GetMethodImplementation(implHandle).MethodDeclaration) is { } k) explicitImpl.Add(k);
                foreach (var iface in interfaces)
                {
                    var ifaceMd = iface.Target.Asm.Md;
                    foreach (var methodHandle in iface.Target.Definition.GetMethods())
                    {
                        var method = ifaceMd.GetMethodDefinition(methodHandle);
                        if ((method.Attributes & MethodAttributes.Abstract) == 0) continue; // default implementation
                        var key = Key(ifaceMd, method, iface.Target.Context);
                        var name = ifaceMd.GetString(method.Name);
                        if (provided.Contains(key) || explicitImpl.Contains(iface.Target.Name + "::" + name)) continue;
                        var label = iface.Target.Name + "::" + name;
                        if (chain.Stop == Stop.Unavailable)
                            _report.Warnings.Add(new CompatWarning(iface.Scope, label, typeName + " may implement " + key + " in base type " + chain.StopName + ", whose assembly is not in this folder"));
                        else
                            Problem(ProblemKind.NotImplemented, iface.Scope, label, typeName + " does not implement " + key, usedBy);
                    }
                }
            }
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
            }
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
