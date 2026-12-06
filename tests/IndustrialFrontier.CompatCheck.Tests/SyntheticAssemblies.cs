using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace IndustrialFrontier.CompatCheck.Tests;

/// <summary>What the synthetic "game" assembly looks like in one build. The defaults are build v1.</summary>
public sealed record GameShape
{
    public bool WidgetExists { get; init; } = true;
    public bool WithX { get; init; } = true;
    public MethodAttributes XAccess { get; init; } = MethodAttributes.Public;
    public bool XOnExternalBase { get; init; }
    public bool WidgetExternalBase { get; init; }
    public bool YTakesLong { get; init; }
    public bool CountIsLong { get; init; }
    public bool TickExists { get; init; } = true;
    public bool TickSealedInDerived { get; init; }
    public bool OpenSealed { get; init; }
    public bool BaseHasExtraAbstract { get; init; }
    public MethodAttributes GenericConstructorAccess { get; init; } = MethodAttributes.Public;
    public bool ThingHasExtraMethod { get; init; }
    /// <summary>Widget.Shared is static in v1; v2 may make it an instance field.</summary>
    public bool SharedIsInstance { get; init; }
    public bool CountIsStatic { get; init; }
    /// <summary>v2 may add an abstract IThing.Reset().</summary>
    public bool ThingHasReset { get; init; }
    /// <summary>v2 may give Base a public non-virtual Reset().</summary>
    public bool BaseHasPublicReset { get; init; }
    /// <summary>Base.Ping() is virtual with a body in v1; v2 may make it abstract.</summary>
    public bool PingAbstract { get; init; }
    /// <summary>The visibility of the nested type Outer.Inner (public in v1).</summary>
    public TypeAttributes InnerAccess { get; init; } = TypeAttributes.NestedPublic;
    /// <summary>The constraint on T of the generic virtual Base.M&lt;T&gt;() (class in v1).</summary>
    public GenericParameterAttributes MConstraint { get; init; } = GenericParameterAttributes.ReferenceTypeConstraint;
    /// <summary>v2 may constrain Holder&lt;T&gt; to T : IThing.</summary>
    public bool HolderRequiresThing { get; init; }
    /// <summary>An [InternalsVisibleTo] entry on the game assembly, if any.</summary>
    public string? FriendEntry { get; init; }
    /// <summary>v2 may add an abstract overload IThing.Do(int).</summary>
    public bool ThingHasDoOverload { get; init; }
    /// <summary>The access of the virtual Base.Hook() (public in v1).</summary>
    public MethodAttributes HookAccess { get; init; } = MethodAttributes.Public;
    /// <summary>The game class ThingImpl implements IThing in v1; v2 may drop the interface.</summary>
    public bool ThingImplDropsThing { get; init; }
    /// <summary>Token is a class in v1; v2 may make it a struct.</summary>
    public bool TokenIsStruct { get; init; }
}

public enum WidgetCaller { Unrelated, DescendantThis, DescendantThisAndOther, DescendantBranchesPastThis, NestedCapturedThis, NestedCapturedBase }

/// <summary>Who uses Outer.Inner. DerivedAndUnrelatedCast: MyOuter creates one, and PluginUser.IsInner only tests "is Inner".</summary>
public enum InnerUser { None, Unrelated, Derived, DerivedAndUnrelatedCast }

/// <summary>Optional extras in the plugin. The defaults add nothing.</summary>
public sealed record PluginShape
{
    /// <summary>MyThing gets a private non-virtual Reset() helper.</summary>
    public bool PrivateReset { get; init; }
    /// <summary>MyThing gets a public virtual newslot Stop() (a "new virtual", not an override).</summary>
    public bool NewSlotStop { get; init; }
    /// <summary>Who creates an Outer.Inner: nobody, an unrelated class, or a class derived from Outer.</summary>
    public InnerUser InnerUser { get; init; }
    /// <summary>PluginUser.MakeHolder() creates a Holder&lt;Open&gt; (false) or a Holder&lt;MyThing&gt; (true).</summary>
    public bool HolderOfThing { get; init; }
    /// <summary>MyThing implements IThing.Do() explicitly (a MethodImpl) instead of with a public method.</summary>
    public bool ExplicitDo { get; init; }
    /// <summary>The plugin declares Box&lt;T&gt; where T : IThing, and PluginUser.MakeBox() creates a Box&lt;ThingImpl&gt;.</summary>
    public bool BoxOfThingImpl { get; init; }
    /// <summary>MyThingChild : MyThing declares a public virtual newslot Run() (hiding the override in MyThing).</summary>
    public bool NewSlotRunInChild { get; init; }
    /// <summary>With BoxOfThingImpl: the argument is the plugin's MyImpl : ThingImpl instead of ThingImpl itself.</summary>
    public bool BoxOfPluginDerived { get; init; }
    /// <summary>MyThing overrides Base.Hook() explicitly, with a newslot HookOverride() and a MethodImpl (as covariant returns are emitted).</summary>
    public bool ExplicitHook { get; init; }
}

public class DetachedCompatBase { }

/// <summary>
/// Emits original synthetic assemblies with PersistedAssemblyBuilder:
///   Game2.Fixture     a stand-in game assembly whose shape varies between builds (v1, v2...)
///   Fixture.Plugin    a stand-in plugin compiled against v1, which references every v1 member below
/// Game2.Fixture (v1):
///   class Widget { int Count; static int Shared; void X(); int Y(int); virtual void Tick(); }
///   class TickHolder : Widget { }            (v2 may seal Tick here)
///   abstract class Base { abstract void Run(); virtual void Ping(); virtual void M&lt;T&gt;() where T : class; virtual void Hook(); }
///   interface IThing { void Do(); }
///   class ThingImpl : IThing { }
///   class Token { }
///   class Open { }
///   class Outer { public class Inner { } }
///   class Holder&lt;T&gt; { }
/// Fixture.Plugin:
///   PluginUser.Use() calls new Widget().X(), reads Count and Shared, calls Y(1)
///   PluginUser.TakeToken(Token)
///   MyThing : Base, IThing     overrides Run and Hook (and Ping, calling base.Ping(), and M&lt;T&gt;), implements Do
///   MyOpen : Open
///   MyWidget : TickHolder      overrides Tick
/// </summary>
public static class SyntheticAssemblies
{
    public const string GameName = "Game2.Fixture";
    public const string PluginName = "Fixture.Plugin";
    private const string Ns = "Game2.Fixture";

    public static void WriteGame(string dir, GameShape shape)
    {
        Directory.CreateDirectory(dir);
        Type? externalBase = null;
        var context = new AssemblyLoadContext("compat-game-base-fixture", isCollectible: true);
        try
        {
            if (shape.XOnExternalBase)
            {
                const string baseName = "Game2.FixtureBase";
                var assembly = new PersistedAssemblyBuilder(new AssemblyName(baseName), typeof(object).Assembly);
                var type = assembly.DefineDynamicModule(baseName).DefineType(baseName + ".WidgetBase", TypeAttributes.Public);
                type.DefineDefaultConstructor(MethodAttributes.Public);
                Ret(type.DefineMethod("X", MethodAttributes.Public, typeof(void), Type.EmptyTypes));
                type.CreateType();
                var bytes = Save(assembly);
                File.WriteAllBytes(Path.Combine(dir, baseName + ".dll"), bytes);
                using var stream = new MemoryStream(bytes);
                externalBase = context.LoadFromStream(stream).GetType(baseName + ".WidgetBase", throwOnError: true);
            }
            File.WriteAllBytes(Path.Combine(dir, GameName + ".dll"), EmitGame(shape, externalBase));
        }
        finally { context.Unload(); }
    }

    /// <summary>Builds the plugin against the given game assembly bytes (loaded only to give Emit its types).</summary>
    public static void WritePlugin(string dir, GameShape compiledAgainst, WidgetCaller caller = WidgetCaller.Unrelated,
        bool mismatchedGenericBase = false, PluginShape? extras = null)
    {
        Directory.CreateDirectory(dir);
        var context = new AssemblyLoadContext("compat-fixture", isCollectible: true);
        try
        {
            using var stream = new MemoryStream(EmitGame(compiledAgainst));
            var game = context.LoadFromStream(stream);
            File.WriteAllBytes(Path.Combine(dir, PluginName + ".dll"), EmitPlugin(game, caller, mismatchedGenericBase, extras ?? new PluginShape()));
        }
        finally { context.Unload(); }
    }

    private static byte[] EmitGame(GameShape shape, Type? externalBase = null)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(GameName) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule(GameName);
        if (shape.FriendEntry is { } friend)
            assembly.SetCustomAttribute(new CustomAttributeBuilder(typeof(InternalsVisibleToAttribute).GetConstructor([typeof(string)])!, [friend]));

        if (shape.WidgetExists)
        {
            var widget = module.DefineType(Ns + ".Widget", TypeAttributes.Public | TypeAttributes.Class, externalBase ?? (shape.WidgetExternalBase ? typeof(DetachedCompatBase) : typeof(object)));
            widget.DefineDefaultConstructor(MethodAttributes.Public);
            widget.DefineField("Count", shape.CountIsLong ? typeof(long) : typeof(int), FieldAttributes.Public | (shape.CountIsStatic ? FieldAttributes.Static : 0));
            widget.DefineField("Shared", typeof(int), FieldAttributes.Public | (shape.SharedIsInstance ? 0 : FieldAttributes.Static));
            if (shape.WithX)
                Ret(widget.DefineMethod("X", shape.XAccess | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
            var y = widget.DefineMethod("Y", MethodAttributes.Public | MethodAttributes.HideBySig, typeof(int), [shape.YTakesLong ? typeof(long) : typeof(int)]);
            var il = y.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            if (shape.TickExists)
                Ret(widget.DefineMethod("Tick", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
            widget.CreateType();

            var holder = module.DefineType(Ns + ".TickHolder", TypeAttributes.Public | TypeAttributes.Class, widget);
        holder.DefineDefaultConstructor(MethodAttributes.Public);
            if (shape.TickSealedInDerived && shape.TickExists)
                Ret(holder.DefineMethod("Tick", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
            holder.CreateType();
        }

        var baseType = module.DefineType(Ns + ".Base", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Abstract);
        baseType.DefineDefaultConstructor(MethodAttributes.Family);
        const MethodAttributes abstractMethod = MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig;
        baseType.DefineMethod("Run", abstractMethod, typeof(void), Type.EmptyTypes);
        if (shape.BaseHasExtraAbstract) baseType.DefineMethod("Stop", abstractMethod, typeof(void), Type.EmptyTypes);
        const MethodAttributes virtualMethod = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig;
        if (shape.PingAbstract) baseType.DefineMethod("Ping", abstractMethod, typeof(void), Type.EmptyTypes);
        else Ret(baseType.DefineMethod("Ping", virtualMethod, typeof(void), Type.EmptyTypes));
        var m = baseType.DefineMethod("M", virtualMethod, typeof(void), Type.EmptyTypes);
        m.DefineGenericParameters("T")[0].SetGenericParameterAttributes(shape.MConstraint);
        Ret(m);
        if (shape.BaseHasPublicReset) Ret(baseType.DefineMethod("Reset", MethodAttributes.Public | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
        Ret(baseType.DefineMethod("Hook", shape.HookAccess | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
        baseType.CreateType();

        var thing = module.DefineType(Ns + ".IThing", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        var thingMembers = new List<(string Name, Type[] Parameters)> { ("Do", Type.EmptyTypes) };
        if (shape.ThingHasExtraMethod) thingMembers.Add(("Undo", Type.EmptyTypes));
        if (shape.ThingHasReset) thingMembers.Add(("Reset", Type.EmptyTypes));
        if (shape.ThingHasDoOverload) thingMembers.Add(("Do", [typeof(int)]));
        foreach (var (name, parameters) in thingMembers) thing.DefineMethod(name, abstractMethod, typeof(void), parameters);
        thing.CreateType();

        var thingImpl = module.DefineType(Ns + ".ThingImpl", TypeAttributes.Public | TypeAttributes.Class);
        thingImpl.DefineDefaultConstructor(MethodAttributes.Public);
        if (!shape.ThingImplDropsThing) thingImpl.AddInterfaceImplementation(thing);
        foreach (var (name, parameters) in thingMembers)
            Ret(thingImpl.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), parameters));
        thingImpl.CreateType();

        var token = shape.TokenIsStruct
            ? module.DefineType(Ns + ".Token", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, typeof(ValueType))
            : module.DefineType(Ns + ".Token", TypeAttributes.Public | TypeAttributes.Class);
        if (!shape.TokenIsStruct) token.DefineDefaultConstructor(MethodAttributes.Public);
        token.CreateType();

        // struct Pod : IEquatable<Pod> { public bool Equals(Pod other) => true; }
        var pod = module.DefineType(Ns + ".Pod", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, typeof(ValueType));
        pod.AddInterfaceImplementation(typeof(IEquatable<>).MakeGenericType(pod));
        var podEquals = pod.DefineMethod("Equals", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(bool), [pod]);
        var podIl = podEquals.GetILGenerator();
        podIl.Emit(OpCodes.Ldc_I4_1);
        podIl.Emit(OpCodes.Ret);
        pod.CreateType();

        var outer = module.DefineType(Ns + ".Outer", TypeAttributes.Public | TypeAttributes.Class);
        outer.DefineDefaultConstructor(MethodAttributes.Public);
        outer.CreateType();
        var inner = outer.DefineNestedType("Inner", shape.InnerAccess | TypeAttributes.Class);
        inner.DefineDefaultConstructor(MethodAttributes.Public);
        inner.CreateType();

        var holderGeneric = module.DefineType(Ns + ".Holder`1", TypeAttributes.Public | TypeAttributes.Class);
        var holderT = holderGeneric.DefineGenericParameters("T")[0];
        if (shape.HolderRequiresThing) holderT.SetInterfaceConstraints(thing);
        holderGeneric.DefineDefaultConstructor(MethodAttributes.Public);
        holderGeneric.CreateType();

        var genericBase = module.DefineType(Ns + ".GenericBase`1", TypeAttributes.Public);
        genericBase.DefineGenericParameters("T");
        var genericConstructor = genericBase.DefineConstructor(shape.GenericConstructorAccess, CallingConventions.Standard, [typeof(int)]);
        var genericBody = genericConstructor.GetILGenerator();
        genericBody.Emit(OpCodes.Ldarg_0);
        genericBody.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        genericBody.Emit(OpCodes.Ret);
        genericBase.CreateType();

        var open = module.DefineType(Ns + ".Open", TypeAttributes.Public | TypeAttributes.Class | (shape.OpenSealed ? TypeAttributes.Sealed : 0));
        open.DefineDefaultConstructor(MethodAttributes.Public);
        open.CreateType();

        return Save(assembly);
    }

    private static byte[] EmitPlugin(Assembly game, WidgetCaller caller, bool mismatchedGenericBase, PluginShape extras)
    {
        var widget = game.GetType(Ns + ".Widget", throwOnError: true)!;
        var holder = game.GetType(Ns + ".TickHolder", throwOnError: true)!;
        var baseType = game.GetType(Ns + ".Base", throwOnError: true)!;
        var thing = game.GetType(Ns + ".IThing", throwOnError: true)!;
        var open = game.GetType(Ns + ".Open", throwOnError: true)!;

        var assembly = new PersistedAssemblyBuilder(new AssemblyName(PluginName) { Version = new Version(0, 1, 0, 0) }, typeof(object).Assembly);
        var module = assembly.DefineDynamicModule(PluginName);

        var user = module.DefineType(PluginName + ".PluginUser", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var use = user.DefineMethod("Use", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes);
        var il = use.GetILGenerator();
        var ctor = widget.GetConstructor(Type.EmptyTypes)!;
        if (caller == WidgetCaller.Unrelated)
        {
            il.Emit(OpCodes.Newobj, ctor);
            il.Emit(OpCodes.Call, widget.GetMethod("X")!);
        }
        il.Emit(OpCodes.Newobj, ctor);
        il.Emit(OpCodes.Ldfld, widget.GetField("Count")!);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldsfld, widget.GetField("Shared")!);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Newobj, ctor);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Call, widget.GetMethod("Y")!);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ret);

        var myThing = module.DefineType(PluginName + ".MyThing", TypeAttributes.Public | TypeAttributes.Class, baseType);
        myThing.AddInterfaceImplementation(thing);
        myThing.DefineDefaultConstructor(MethodAttributes.Public);
        const MethodAttributes overrideMethod = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig;
        Ret(myThing.DefineMethod("Run", overrideMethod, typeof(void), Type.EmptyTypes));
        if (extras.ExplicitDo)
        {
            var explicitDo = myThing.DefineMethod(Ns + ".IThing.Do", MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
            Ret(explicitDo);
            myThing.DefineMethodOverride(explicitDo, thing.GetMethod("Do", Type.EmptyTypes)!);
        }
        else Ret(myThing.DefineMethod("Do", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
        if (extras.ExplicitHook)
        {
            var hookOverride = myThing.DefineMethod("HookOverride", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes);
            Ret(hookOverride);
            myThing.DefineMethodOverride(hookOverride, baseType.GetMethod("Hook", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!);
        }
        else Ret(myThing.DefineMethod("Hook", overrideMethod, typeof(void), Type.EmptyTypes));
        // override void Ping() { base.Ping(); }
        var ping = myThing.DefineMethod("Ping", overrideMethod, typeof(void), Type.EmptyTypes).GetILGenerator();
        ping.Emit(OpCodes.Ldarg_0);
        ping.Emit(OpCodes.Call, baseType.GetMethod("Ping")!);
        ping.Emit(OpCodes.Ret);
        // override void M<T>() with the constraints of v1, as the compiler copies them.
        var m = myThing.DefineMethod("M", overrideMethod, typeof(void), Type.EmptyTypes);
        m.DefineGenericParameters("T")[0].SetGenericParameterAttributes(baseType.GetMethod("M")!.GetGenericArguments()[0].GenericParameterAttributes);
        Ret(m);
        if (extras.PrivateReset) Ret(myThing.DefineMethod("Reset", MethodAttributes.Private | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
        if (extras.NewSlotStop) Ret(myThing.DefineMethod("Stop", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
        myThing.CreateType();
        if (extras.NewSlotRunInChild)
        {
            var child = module.DefineType(PluginName + ".MyThingChild", TypeAttributes.Public | TypeAttributes.Class, myThing);
            child.DefineDefaultConstructor(MethodAttributes.Public);
            Ret(child.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
            child.CreateType();
        }

        // static bool Same<T>(T a, T b) where T : IEquatable<T> => a.Equals(b);   static void UsePod() { Same<Pod>(default, default); }
        var podType = game.GetType(Ns + ".Pod", throwOnError: true)!;
        var same = user.DefineMethod("Same", MethodAttributes.Public | MethodAttributes.Static);
        var sameT = same.DefineGenericParameters("T")[0];
        sameT.SetInterfaceConstraints(typeof(IEquatable<>).MakeGenericType(sameT));
        same.SetReturnType(typeof(bool));
        same.SetParameters(sameT, sameT);
        var sameIl = same.GetILGenerator();
        sameIl.Emit(OpCodes.Ldarga_S, (byte)0);
        sameIl.Emit(OpCodes.Ldarg_1);
        sameIl.Emit(OpCodes.Constrained, sameT);
        sameIl.Emit(OpCodes.Callvirt, TypeBuilder.GetMethod(typeof(IEquatable<>).MakeGenericType(sameT), typeof(IEquatable<>).GetMethod("Equals")!));
        sameIl.Emit(OpCodes.Ret);
        var usePod = user.DefineMethod("UsePod", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
        var podLocal = usePod.DeclareLocal(podType);
        usePod.Emit(OpCodes.Ldloca_S, podLocal);
        usePod.Emit(OpCodes.Initobj, podType);
        usePod.Emit(OpCodes.Ldloc, podLocal);
        usePod.Emit(OpCodes.Ldloc, podLocal);
        usePod.Emit(OpCodes.Call, same.MakeGenericMethod(podType));
        usePod.Emit(OpCodes.Pop);
        usePod.Emit(OpCodes.Ret);

        // static void TakeToken(Token token) { }
        Ret(user.DefineMethod("TakeToken", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [game.GetType(Ns + ".Token", throwOnError: true)!]));

        if (extras.BoxOfThingImpl)
        {
            // class Box<T> where T : IThing { }   static void MakeBox() { new Box<ThingImpl>(); }
            var box = module.DefineType(PluginName + ".Box`1", TypeAttributes.Public | TypeAttributes.Class);
            box.DefineGenericParameters("T")[0].SetInterfaceConstraints(thing);
            var boxCtor = box.DefineDefaultConstructor(MethodAttributes.Public);
            box.CreateType();
            Type boxArgument = game.GetType(Ns + ".ThingImpl", throwOnError: true)!;
            if (extras.BoxOfPluginDerived)
            {
                var myImpl = module.DefineType(PluginName + ".MyImpl", TypeAttributes.Public | TypeAttributes.Class, boxArgument);
                myImpl.DefineDefaultConstructor(MethodAttributes.Public);
                myImpl.CreateType();
                boxArgument = myImpl;
            }
            var makeBox = user.DefineMethod("MakeBox", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
            makeBox.Emit(OpCodes.Newobj, TypeBuilder.GetConstructor(box.MakeGenericType(boxArgument), boxCtor));
            makeBox.Emit(OpCodes.Pop);
            makeBox.Emit(OpCodes.Ret);
        }

        // static void MakeHolder() { new Holder<Open or MyThing>(); }
        var makeHolder = user.DefineMethod("MakeHolder", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
        var holderOpen = game.GetType(Ns + ".Holder`1", throwOnError: true)!;
        makeHolder.Emit(OpCodes.Newobj, extras.HolderOfThing
            ? TypeBuilder.GetConstructor(holderOpen.MakeGenericType(myThing), holderOpen.GetConstructor(Type.EmptyTypes)!)
            : holderOpen.MakeGenericType(open).GetConstructor(Type.EmptyTypes)!);
        makeHolder.Emit(OpCodes.Pop);
        makeHolder.Emit(OpCodes.Ret);

        // Outer.Inner created by an unrelated type (PluginUser) or by a type derived from Outer (MyOuter).
        var outerType = game.GetType(Ns + ".Outer", throwOnError: true)!;
        var innerCtor = outerType.GetNestedType("Inner", BindingFlags.Public | BindingFlags.NonPublic)!.GetConstructor(Type.EmptyTypes)!;
        if (extras.InnerUser == InnerUser.Unrelated)
        {
            var make = user.DefineMethod("MakeInner", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
            make.Emit(OpCodes.Newobj, innerCtor);
            make.Emit(OpCodes.Pop);
            make.Emit(OpCodes.Ret);
        }
        if (extras.InnerUser == InnerUser.DerivedAndUnrelatedCast)
        {
            var isInner = user.DefineMethod("IsInner", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [typeof(object)]).GetILGenerator();
            isInner.Emit(OpCodes.Ldarg_0);
            isInner.Emit(OpCodes.Isinst, innerCtor.DeclaringType!);
            isInner.Emit(OpCodes.Pop);
            isInner.Emit(OpCodes.Ret);
        }
        if (extras.InnerUser is InnerUser.Derived or InnerUser.DerivedAndUnrelatedCast)
        {
            var myOuter = module.DefineType(PluginName + ".MyOuter", TypeAttributes.Public | TypeAttributes.Class, outerType);
            myOuter.DefineDefaultConstructor(MethodAttributes.Public);
            var make = myOuter.DefineMethod("MakeInner", MethodAttributes.Public, typeof(void), Type.EmptyTypes).GetILGenerator();
            make.Emit(OpCodes.Newobj, innerCtor);
            make.Emit(OpCodes.Pop);
            make.Emit(OpCodes.Ret);
            myOuter.CreateType();
        }
        user.CreateType();

        var myOpen = module.DefineType(PluginName + ".MyOpen", TypeAttributes.Public | TypeAttributes.Class, open);
        myOpen.DefineDefaultConstructor(MethodAttributes.Public);
        myOpen.CreateType();

        var myWidget = module.DefineType(PluginName + ".MyWidget", TypeAttributes.Public | TypeAttributes.Class, holder);
        myWidget.DefineDefaultConstructor(MethodAttributes.Public);
        Ret(myWidget.DefineMethod("Tick", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, typeof(void), Type.EmptyTypes));
        if (caller is WidgetCaller.NestedCapturedThis or WidgetCaller.NestedCapturedBase)
        {
            // Same nesting and field names in both cases. Only the signature establishes the receiver's type.
            var nested = myWidget.DefineNestedType("Nested", TypeAttributes.NestedPrivate);
            var field = nested.DefineField("Receiver", caller == WidgetCaller.NestedCapturedThis ? myWidget : widget, FieldAttributes.Public);
            var nestedCtor = nested.DefineDefaultConstructor(MethodAttributes.Public);
            var invoke = nested.DefineMethod("Invoke", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
            var body = invoke.GetILGenerator();
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Ldfld, field);
            body.Emit(OpCodes.Call, widget.GetMethod("X")!);
            body.Emit(OpCodes.Ret);
            var entry = myWidget.DefineMethod("CallX", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
            body = entry.GetILGenerator();
            body.Emit(OpCodes.Newobj, nestedCtor);
            body.Emit(OpCodes.Dup);
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Stfld, field);
            body.Emit(OpCodes.Call, invoke);
            body.Emit(OpCodes.Ret);
            nested.CreateType();
        }
        else if (caller != WidgetCaller.Unrelated)
        {
            var alsoOtherReceiver = caller is WidgetCaller.DescendantThisAndOther or WidgetCaller.DescendantBranchesPastThis;
            var callX = myWidget.DefineMethod("CallX", MethodAttributes.Public, typeof(void), alsoOtherReceiver ? [widget] : []);
            var body = callX.GetILGenerator();
            var target = widget.GetMethod("X")!;
            var call = body.DefineLabel();
            if (caller == WidgetCaller.DescendantBranchesPastThis)
            {
                body.Emit(OpCodes.Ldarg_1);
                body.Emit(OpCodes.Br_S, call);
            }
            body.Emit(OpCodes.Ldarg_0);
            body.MarkLabel(call);
            body.Emit(OpCodes.Call, target);
            if (caller == WidgetCaller.DescendantThisAndOther)
            {
                body.Emit(OpCodes.Ldarg_1);
                body.Emit(OpCodes.Call, target);
            }
            body.Emit(OpCodes.Ret);
        }
        myWidget.CreateType();

        var genericBase = game.GetType(Ns + ".GenericBase`1", throwOnError: true)!;
        var derived = module.DefineType(PluginName + ".GenericDerived", TypeAttributes.Public, genericBase.MakeGenericType(typeof(int)));
        var derivedConstructor = derived.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(int)]);
        var constructorTarget = genericBase.MakeGenericType(mismatchedGenericBase ? typeof(string) : typeof(int))
            .GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, [typeof(int)])!;
        var constructorBody = derivedConstructor.GetILGenerator();
        constructorBody.Emit(OpCodes.Ldarg_0);
        constructorBody.Emit(OpCodes.Ldarg_1);
        constructorBody.Emit(OpCodes.Call, constructorTarget);
        constructorBody.Emit(OpCodes.Ret);
        derived.CreateType();

        return Save(assembly);
    }

    public const string SiblingName = "Fixture.Sibling";
    public const string DriverName = "Fixture.Driver";

    /// <summary>
    /// A first-party pair, as the Dev LedgerDriver and the plugin: Fixture.Sibling declares
    /// <c>SiblingThing : Game2.Fixture.ThingImpl</c>; Fixture.Driver's <c>DriverUser.Make()</c> creates a
    /// <c>Holder&lt;SiblingThing&gt;</c> and <c>DriverUser.Use()</c> calls <c>new Widget().X()</c>. Both are compiled against
    /// <paramref name="compiledAgainst"/>. The sibling is written beside the driver only when <paramref name="withSibling"/>.
    /// With <paramref name="directInterface"/>, SiblingThing instead derives from object and implements IThing itself.
    /// </summary>
    public static void WriteFirstPartyDriver(string dir, GameShape compiledAgainst, bool withSibling = true, bool directInterface = false)
    {
        Directory.CreateDirectory(dir);
        var context = new AssemblyLoadContext("compat-first-party-fixture", isCollectible: true);
        try
        {
            using var gameStream = new MemoryStream(EmitGame(compiledAgainst));
            var game = context.LoadFromStream(gameStream);

            var siblingAssembly = new PersistedAssemblyBuilder(new AssemblyName(SiblingName) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
            var siblingType = siblingAssembly.DefineDynamicModule(SiblingName)
                .DefineType(SiblingName + ".SiblingThing", TypeAttributes.Public | TypeAttributes.Class,
                    directInterface ? typeof(object) : game.GetType(Ns + ".ThingImpl", throwOnError: true)!);
            siblingType.DefineDefaultConstructor(MethodAttributes.Public);
            if (directInterface)
            {
                var thing = game.GetType(Ns + ".IThing", throwOnError: true)!;
                siblingType.AddInterfaceImplementation(thing);
                foreach (var member in thing.GetMethods())
                    Ret(siblingType.DefineMethod(member.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig,
                        member.ReturnType, member.GetParameters().Select(p => p.ParameterType).ToArray()));
            }
            siblingType.CreateType();
            var siblingBytes = Save(siblingAssembly);
            if (withSibling) File.WriteAllBytes(Path.Combine(dir, SiblingName + ".dll"), siblingBytes);
            using var siblingStream = new MemoryStream(siblingBytes);
            var sibling = context.LoadFromStream(siblingStream).GetType(SiblingName + ".SiblingThing", throwOnError: true)!;

            var driverAssembly = new PersistedAssemblyBuilder(new AssemblyName(DriverName) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
            var user = driverAssembly.DefineDynamicModule(DriverName)
                .DefineType(DriverName + ".DriverUser", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class);
            var make = user.DefineMethod("Make", MethodAttributes.Public | MethodAttributes.Static, typeof(object), Type.EmptyTypes).GetILGenerator();
            make.Emit(OpCodes.Newobj, game.GetType(Ns + ".Holder`1", throwOnError: true)!.MakeGenericType(sibling).GetConstructor(Type.EmptyTypes)!);
            make.Emit(OpCodes.Ret);
            var widget = game.GetType(Ns + ".Widget", throwOnError: true)!;
            var use = user.DefineMethod("Use", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
            use.Emit(OpCodes.Newobj, widget.GetConstructor(Type.EmptyTypes)!);
            use.Emit(OpCodes.Callvirt, widget.GetMethod("X")!);
            use.Emit(OpCodes.Ret);
            user.CreateType();
            File.WriteAllBytes(Path.Combine(dir, DriverName + ".dll"), Save(driverAssembly));
        }
        finally { context.Unload(); }
    }

    private static void Ret(MethodBuilder method) => method.GetILGenerator().Emit(OpCodes.Ret);

    private static byte[] Save(PersistedAssemblyBuilder assembly)
    {
        using var stream = new MemoryStream();
        assembly.Save(stream);
        return stream.ToArray();
    }
}
