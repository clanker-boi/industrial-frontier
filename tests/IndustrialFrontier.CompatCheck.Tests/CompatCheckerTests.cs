using System.Reflection;
using System.Runtime.Loader;
using Xunit;

namespace IndustrialFrontier.CompatCheck.Tests;

/// <summary>
/// The plugin is always compiled against game build v1; each test checks it against a v2 that changes one thing.
/// All assemblies are synthetic (see <see cref="SyntheticAssemblies"/>).
/// </summary>
public sealed class CompatCheckerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "if-compat-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _pluginDir;

    public CompatCheckerTests()
    {
        _pluginDir = Path.Combine(_root, "plugin");
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape());
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private CompatReport CheckAgainst(GameShape shape, string name)
    {
        var gameDir = Path.Combine(_root, name);
        SyntheticAssemblies.WriteGame(gameDir, shape);
        using var checker = new CompatChecker(gameDir);
        return checker.Check(Path.Combine(_pluginDir, SyntheticAssemblies.PluginName + ".dll"));
    }

    [Fact]
    public void PublicMemberMadeProtectedFailsForUnrelatedCaller()
    {
        var report = CheckAgainst(new GameShape { XAccess = MethodAttributes.Family }, "v2-x-protected");
        var context = new AssemblyLoadContext("compat-review", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(Path.Combine(_root, "v2-x-protected", SyntheticAssemblies.GameName + ".dll"));
            var plugin = context.LoadFromAssemblyPath(Path.Combine(_pluginDir, SyntheticAssemblies.PluginName + ".dll"));
            var invocation = Assert.Throws<TargetInvocationException>(() =>
                plugin.GetType("Fixture.Plugin.PluginUser")!.GetMethod("Use")!.Invoke(null, null));
            Assert.IsType<MethodAccessException>(invocation.InnerException);
        }
        finally { context.Unload(); }
        Assert.Equal("Game2.Fixture.Widget::X", Single(report, ProblemKind.InaccessibleMember).Target);
    }

    [Fact]
    public void UnresolvedBaseHierarchyFailsForRequiredMember()
    {
        var report = CheckAgainst(new GameShape { WithX = false, WidgetExternalBase = true }, "v2-unavailable-base");
        var problem = Single(report, ProblemKind.MissingMember);
        Assert.Equal("Game2.Fixture.Widget::X", problem.Target);
        Assert.Contains("base hierarchy could not be resolved", problem.Detail);
    }

    [Fact]
    public void InheritedMemberStillResolvesAcrossKnownGameAssemblies()
    {
        var report = CheckAgainst(new GameShape { WithX = false, XOnExternalBase = true }, "v2-known-base");
        Assert.True(report.Passed, string.Join("; ", report.Problems));
    }

    [Fact]
    public void ResolvedMembersDoNotFailBecauseOfAnUnknownAncestor()
    {
        var report = CheckAgainst(new GameShape { WidgetExternalBase = true }, "v2-base-not-needed");
        Assert.True(report.Passed, string.Join("; ", report.Problems));
    }

    [Fact]
    public void ProtectedAccessFromADescendantOnThisIsPreserved()
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), WidgetCaller.DescendantThis);
        var report = CheckAgainst(new GameShape { XAccess = MethodAttributes.Family }, "v2-protected-this");
        Assert.True(report.Passed, string.Join("; ", report.Problems));
        var context = new AssemblyLoadContext("compat-descendant-this", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(Path.Combine(_root, "v2-protected-this", SyntheticAssemblies.GameName + ".dll"));
            var plugin = context.LoadFromAssemblyPath(Path.Combine(_pluginDir, SyntheticAssemblies.PluginName + ".dll"));
            var descendant = plugin.GetType("Fixture.Plugin.MyWidget", throwOnError: true)!;
            descendant.GetMethod("CallX")!.Invoke(Activator.CreateInstance(descendant), null);
        }
        finally { context.Unload(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProtectedGenericConstructorRequiresTheExactDirectBase(bool mismatchedBase)
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), mismatchedGenericBase: mismatchedBase);
        const string game = "v2-protected-generic-constructor";
        var report = CheckAgainst(new GameShape { GenericConstructorAccess = MethodAttributes.Family }, game);
        if (mismatchedBase)
        {
            Assert.Equal("Game2.Fixture.GenericBase`1::.ctor", Single(report, ProblemKind.InaccessibleMember).Target);
            return;
        }

        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, plugin =>
        {
            var derived = plugin.GetType("Fixture.Plugin.GenericDerived", throwOnError: true)!;
            Assert.NotNull(Activator.CreateInstance(derived, 42));
        });
    }

    [Theory]
    [InlineData(WidgetCaller.NestedCapturedThis, true)]
    [InlineData(WidgetCaller.NestedCapturedBase, false)]
    public void NestedProtectedAccessRequiresTheCapturedDescendantType(WidgetCaller caller, bool expected)
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), caller);
        const string game = "v2-protected-nested";
        var report = CheckAgainst(new GameShape { XAccess = MethodAttributes.Family }, game);
        if (!expected)
        {
            Assert.Equal("Game2.Fixture.Widget::X", Single(report, ProblemKind.InaccessibleMember).Target);
            return;
        }

        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, plugin =>
        {
            var descendant = plugin.GetType("Fixture.Plugin.MyWidget", throwOnError: true)!;
            descendant.GetMethod("CallX")!.Invoke(Activator.CreateInstance(descendant), null);
        });
    }

    private void WithSyntheticPlugin(string game, Action<Assembly> check)
    {
        var context = new AssemblyLoadContext("compat-protected-use", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(Path.Combine(_root, game, SyntheticAssemblies.GameName + ".dll"));
            check(context.LoadFromAssemblyPath(Path.Combine(_pluginDir, SyntheticAssemblies.PluginName + ".dll")));
        }
        finally { context.Unload(); }
    }

    [Theory]
    [InlineData(WidgetCaller.DescendantThisAndOther)]
    [InlineData(WidgetCaller.DescendantBranchesPastThis)]
    public void ProtectedAccessFromADescendantStillRequiresAProvenReceiverAtEveryUse(WidgetCaller caller)
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), caller);
        var report = CheckAgainst(new GameShape { XAccess = MethodAttributes.Family }, "v2-protected-other");
        Assert.Equal("Game2.Fixture.Widget::X", Single(report, ProblemKind.InaccessibleMember).Target);
    }

    private static CompatProblem Single(CompatReport report, ProblemKind kind)
    {
        Assert.False(report.Passed);
        var problem = Assert.Single(report.Problems);
        Assert.Equal(kind, problem.Kind);
        Assert.Equal(SyntheticAssemblies.GameName, problem.Assembly);
        return problem;
    }

    [Fact]
    public void SameBuildPasses()
    {
        var report = CheckAgainst(new GameShape(), "v1");
        Assert.True(report.Passed, string.Join("; ", report.Problems));
        Assert.Empty(report.Warnings);
        var game = Assert.Single(report.Assemblies);
        Assert.Equal(SyntheticAssemblies.GameName, game.Name);
        Assert.Equal("1.0.0.0", game.FoundVersion);
        Assert.True(game.TypesChecked >= 5, "every referenced game type is checked");
        Assert.True(game.MembersChecked >= 6, "every referenced game member is checked");
        Assert.Equal("plugin/" + SyntheticAssemblies.PluginName + ".dll", report.Plugin);
    }

    [Fact]
    public void RemovedMethodIsReported()
    {
        var problem = Single(CheckAgainst(new GameShape { WithX = false }, "v2-no-x"), ProblemKind.MissingMember);
        Assert.Equal("Game2.Fixture.Widget::X", problem.Target);
        Assert.Contains("instance System.Void ()", problem.Detail);
        Assert.Equal(["Fixture.Plugin.PluginUser::Use"], problem.UsedBy);
    }

    [Fact]
    public void ChangedParameterTypeIsASignatureMismatch()
    {
        var problem = Single(CheckAgainst(new GameShape { YTakesLong = true }, "v2-y-long"), ProblemKind.SignatureMismatch);
        Assert.Equal("Game2.Fixture.Widget::Y", problem.Target);
        Assert.Contains("expected method instance System.Int32 (System.Int32)", problem.Detail);
        Assert.Contains("the game has method instance System.Int32 (System.Int64)", problem.Detail);
    }

    [Fact]
    public void ChangedFieldTypeIsASignatureMismatch()
    {
        var problem = Single(CheckAgainst(new GameShape { CountIsLong = true }, "v2-count-long"), ProblemKind.SignatureMismatch);
        Assert.Equal("Game2.Fixture.Widget::Count", problem.Target);
        Assert.Contains("expected field System.Int32", problem.Detail);
        Assert.Contains("field System.Int64", problem.Detail);
    }

    [Fact]
    public void MemberThatIsNoLongerPublicIsReported()
    {
        var problem = Single(CheckAgainst(new GameShape { XAccess = MethodAttributes.Assembly }, "v2-x-internal"), ProblemKind.InaccessibleMember);
        Assert.Equal("Game2.Fixture.Widget::X", problem.Target);
    }

    [Fact]
    public void RemovedTypeIsReported()
    {
        var report = CheckAgainst(new GameShape { WidgetExists = false }, "v2-no-widget");
        Assert.False(report.Passed);
        var missing = report.Problems.Where(p => p.Kind == ProblemKind.MissingType).Select(p => p.Target).Order().ToArray();
        Assert.Equal(["Game2.Fixture.TickHolder", "Game2.Fixture.Widget"], missing);
        // Members of a missing type are not reported again, one by one.
        Assert.DoesNotContain(report.Problems, p => p.Kind is ProblemKind.MissingMember or ProblemKind.SignatureMismatch);
    }

    [Fact]
    public void SealedBaseTypeIsReported()
    {
        var problem = Single(CheckAgainst(new GameShape { OpenSealed = true }, "v2-open-sealed"), ProblemKind.SealedBaseType);
        Assert.Equal("Game2.Fixture.Open", problem.Target);
        Assert.Equal(["Fixture.Plugin.MyOpen"], problem.UsedBy);
    }

    [Fact]
    public void NewAbstractMemberIsReported()
    {
        var problem = Single(CheckAgainst(new GameShape { BaseHasExtraAbstract = true }, "v2-base-stop"), ProblemKind.NotImplemented);
        Assert.Equal("Game2.Fixture.Base::Stop", problem.Target);
        Assert.Contains("Fixture.Plugin.MyThing", problem.Detail);
    }

    [Fact]
    public void NewInterfaceMemberIsReported()
    {
        var problem = Single(CheckAgainst(new GameShape { ThingHasExtraMethod = true }, "v2-thing-undo"), ProblemKind.NotImplemented);
        Assert.Equal("Game2.Fixture.IThing::Undo", problem.Target);
    }

    [Fact]
    public void OverrideOfRemovedVirtualIsReported()
    {
        var problem = Single(CheckAgainst(new GameShape { TickExists = false }, "v2-no-tick"), ProblemKind.OverrideTargetMissing);
        Assert.Contains("Fixture.Plugin.MyWidget::Tick", problem.Detail);
    }

    [Fact]
    public void OverrideOfNowSealedVirtualIsReported()
    {
        var problem = Single(CheckAgainst(new GameShape { TickSealedInDerived = true }, "v2-tick-sealed"), ProblemKind.OverridesSealed);
        Assert.Contains("Fixture.Plugin.MyWidget::Tick", problem.Detail);
    }

    [Fact]
    public void MissingGameAssemblyIsReported()
    {
        var emptyDir = Path.Combine(_root, "empty");
        Directory.CreateDirectory(emptyDir);
        using var checker = new CompatChecker(emptyDir);
        var report = checker.Check(Path.Combine(_pluginDir, SyntheticAssemblies.PluginName + ".dll"));
        var problem = Assert.Single(report.Problems);
        Assert.Equal(ProblemKind.MissingAssembly, problem.Kind);
        Assert.Equal(SyntheticAssemblies.GameName, problem.Assembly);
    }

    // ---- Review fixes: each break is also shown to fail at runtime when the synthetic plugin runs against v2. -----

    /// <summary>Runs <paramref name="action"/> against the plugin loaded with game build <paramref name="game"/> and returns what it threw.</summary>
    private Exception RuntimeFailure(string game, Action<Assembly> action)
    {
        Exception? thrown = null;
        WithSyntheticPlugin(game, plugin =>
        {
            try { action(plugin); }
            catch (TargetInvocationException ex) { thrown = ex.InnerException; }
            catch (Exception ex) { thrown = ex; }
        });
        Assert.NotNull(thrown);
        return thrown!;
    }

    private static void CallUse(Assembly plugin) => plugin.GetType("Fixture.Plugin.PluginUser", throwOnError: true)!.GetMethod("Use")!.Invoke(null, null);
    private static Type MyThing(Assembly plugin) => plugin.GetType("Fixture.Plugin.MyThing", throwOnError: true)!;

    [Fact]
    public void StaticFieldThatBecameAnInstanceFieldIsASignatureMismatch()
    {
        const string game = "v2-shared-instance";
        var problem = Single(CheckAgainst(new GameShape { SharedIsInstance = true }, game), ProblemKind.SignatureMismatch);
        Assert.Equal("Game2.Fixture.Widget::Shared", problem.Target);
        Assert.Contains("uses it as a static field", problem.Detail);
        Assert.Contains("the game has instance field", problem.Detail);
        Assert.IsType<InvalidProgramException>(RuntimeFailure(game, CallUse));
    }

    [Fact]
    public void InstanceFieldThatBecameStaticIsASignatureMismatch()
    {
        const string game = "v2-count-static";
        var problem = Single(CheckAgainst(new GameShape { CountIsStatic = true }, game), ProblemKind.SignatureMismatch);
        Assert.Equal("Game2.Fixture.Widget::Count", problem.Target);
        Assert.Contains("uses it as an instance field", problem.Detail);
        // The runtime tolerates ldfld on a static field, so this one does not throw: every instance silently shares one
        // value. Rejected anyway: the plugin's meaning changed, and a false pass is worse than a false reject.
        WithSyntheticPlugin(game, CallUse);
    }

    [Fact]
    public void NewInterfaceMemberIsNotImplementedByAPrivateNonVirtualHelper()
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { PrivateReset = true });
        const string game = "v2-thing-reset-private";
        var problem = Single(CheckAgainst(new GameShape { ThingHasReset = true }, game), ProblemKind.NotImplemented);
        Assert.Equal("Game2.Fixture.IThing::Reset", problem.Target);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin => MyThing(plugin)));
    }

    [Fact]
    public void NewInterfaceMemberIsNotImplementedByANonVirtualGameBaseMethod()
    {
        const string game = "v2-thing-reset-base";
        var problem = Single(CheckAgainst(new GameShape { ThingHasReset = true, BaseHasPublicReset = true }, game), ProblemKind.NotImplemented);
        Assert.Equal("Game2.Fixture.IThing::Reset", problem.Target);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin => MyThing(plugin)));
    }

    [Fact]
    public void NewAbstractMemberIsNotImplementedByANewVirtual()
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { NewSlotStop = true });
        const string game = "v2-base-stop-newslot";
        var problem = Single(CheckAgainst(new GameShape { BaseHasExtraAbstract = true }, game), ProblemKind.NotImplemented);
        Assert.Equal("Game2.Fixture.Base::Stop", problem.Target);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin => MyThing(plugin)));
    }

    [Fact]
    public void BaseCallToAMethodThatBecameAbstractIsReported()
    {
        const string game = "v2-ping-abstract";
        var problem = Single(CheckAgainst(new GameShape { PingAbstract = true }, game), ProblemKind.CallsAbstract);
        Assert.Equal("Game2.Fixture.Base::Ping", problem.Target);
        Assert.Equal(["Fixture.Plugin.MyThing::Ping"], problem.UsedBy);
        Assert.IsType<BadImageFormatException>(RuntimeFailure(game, plugin =>
        {
            var type = MyThing(plugin);
            type.GetMethod("Ping")!.Invoke(Activator.CreateInstance(type), null);
        }));
    }

    [Theory]
    [InlineData(InnerUser.Unrelated, false)]
    [InlineData(InnerUser.DerivedAndUnrelatedCast, false)]
    [InlineData(InnerUser.Derived, true)]
    public void NestedProtectedTypeRequiresADerivedUser(InnerUser user, bool expected)
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { InnerUser = user });
        const string game = "v2-inner-protected";
        var report = CheckAgainst(new GameShape { InnerAccess = TypeAttributes.NestedFamily }, game);
        if (!expected)
        {
            Assert.Equal("Game2.Fixture.Outer/Inner", Single(report, ProblemKind.InaccessibleType).Target);
            var unrelated = user == InnerUser.Unrelated ? "MakeInner" : "IsInner";
            var failure = RuntimeFailure(game, plugin =>
            {
                var method = plugin.GetType("Fixture.Plugin.PluginUser", throwOnError: true)!.GetMethod(unrelated)!;
                method.Invoke(null, method.GetParameters().Length == 0 ? null : [new object()]);
            });
            Assert.IsType(user == InnerUser.Unrelated ? typeof(MethodAccessException) : typeof(TypeAccessException), failure);
            return;
        }

        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, plugin =>
        {
            var derived = plugin.GetType("Fixture.Plugin.MyOuter", throwOnError: true)!;
            derived.GetMethod("MakeInner")!.Invoke(Activator.CreateInstance(derived), null);
        });
    }

    [Theory]
    [InlineData(GenericParameterAttributes.None)]
    [InlineData(GenericParameterAttributes.NotNullableValueTypeConstraint)]
    public void ChangedConstraintsOfAnOverriddenGenericMethodAreReported(GenericParameterAttributes v2Constraint)
    {
        var game = "v2-m-constraint-" + (int)v2Constraint;
        var problem = Single(CheckAgainst(new GameShape { MConstraint = v2Constraint }, game), ProblemKind.ConstraintMismatch);
        Assert.Equal("Game2.Fixture.Base::M", problem.Target);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin => MyThing(plugin)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewConstraintOnAGameGenericNeedsAProvenArgument(bool holderOfThing)
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { HolderOfThing = holderOfThing });
        var game = "v2-holder-thing-" + holderOfThing;
        var report = CheckAgainst(new GameShape { HolderRequiresThing = true }, game);
        Action<Assembly> makeHolder = plugin => plugin.GetType("Fixture.Plugin.PluginUser", throwOnError: true)!.GetMethod("MakeHolder")!.Invoke(null, null);
        if (!holderOfThing)
        {
            var problem = Single(report, ProblemKind.ConstraintMismatch);
            Assert.Equal("Game2.Fixture.Holder`1", problem.Target);
            Assert.Contains("Game2.Fixture.IThing", problem.Detail);
            Assert.IsType<TypeLoadException>(RuntimeFailure(game, makeHolder));
            return;
        }

        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, makeHolder);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FriendEntryWithAPublicKeyDoesNotAdmitAnUnsignedPlugin(bool withKey)
    {
        var key = Convert.ToHexString(typeof(object).Assembly.GetName().GetPublicKey()!);
        var entry = SyntheticAssemblies.PluginName + (withKey ? ", PublicKey=" + key : "");
        var game = "v2-x-friend-" + withKey;
        var report = CheckAgainst(new GameShape { XAccess = MethodAttributes.Assembly, FriendEntry = entry }, game);
        if (withKey)
        {
            Assert.Equal("Game2.Fixture.Widget::X", Single(report, ProblemKind.InaccessibleMember).Target);
            Assert.IsType<MethodAccessException>(RuntimeFailure(game, CallUse));
            return;
        }

        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, CallUse);
    }

    [Theory]
    [InlineData("Fixture.Plugin", "Fixture.Plugin", null, true)]
    [InlineData(" Fixture.Plugin , PublicKey=00AB ", "Fixture.Plugin", "00AB", true)]
    [InlineData("Fixture.Plugin, PublicKeyToken=0011223344556677", "Fixture.Plugin", null, false)]
    [InlineData("Fixture.Plugin, Version=1.0.0.0", "Fixture.Plugin", null, false)]
    public void FriendEntriesAreParsedStrictly(string entry, string name, string? key, bool valid)
    {
        Assert.Equal((name, key, valid), GameAssembly.ParseFriend(entry));
    }

    [Fact]
    public void NewOverloadOfAnExplicitlyImplementedInterfaceMemberIsNotImplemented()
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { ExplicitDo = true });
        Assert.True(CheckAgainst(new GameShape(), "v1-explicit-do").Passed);
        const string game = "v2-thing-do-overload";
        var problem = Single(CheckAgainst(new GameShape { ThingHasDoOverload = true }, game), ProblemKind.NotImplemented);
        Assert.Equal("Game2.Fixture.IThing::Do", problem.Target);
        Assert.Contains("System.Int32", problem.Detail);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin => MyThing(plugin)));
    }

    [Fact]
    public void OverrideOfAGameVirtualThatBecameInternalIsReported()
    {
        const string game = "v2-hook-internal";
        var problem = Single(CheckAgainst(new GameShape { HookAccess = MethodAttributes.Assembly | MethodAttributes.CheckAccessOnOverride }, game),
            ProblemKind.InaccessibleMember);
        Assert.Equal("Game2.Fixture.Base::Hook", problem.Target);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin => MyThing(plugin)));
    }

    [Fact]
    public void NewSlotInADerivedPluginClassDoesNotHideTheBaseOverride()
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { NewSlotRunInChild = true });
        const string game = "v1-newslot-child";
        var report = CheckAgainst(new GameShape(), game);
        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, plugin => Activator.CreateInstance(plugin.GetType("Fixture.Plugin.MyThingChild", throwOnError: true)!));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PluginGenericOfAGameTypeNeedsTheGameTypeToStillSatisfyItsConstraints(bool dropped, bool pluginDerived)
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { BoxOfThingImpl = true, BoxOfPluginDerived = pluginDerived });
        var game = "v2-thingimpl-" + dropped + "-" + pluginDerived;
        var report = CheckAgainst(new GameShape { ThingImplDropsThing = dropped }, game);
        Action<Assembly> makeBox = plugin => plugin.GetType("Fixture.Plugin.PluginUser", throwOnError: true)!.GetMethod("MakeBox")!.Invoke(null, null);
        if (dropped)
        {
            var problem = Single(report, ProblemKind.ConstraintMismatch);
            Assert.Equal("Fixture.Plugin.Box`1", problem.Target);
            Assert.Contains(pluginDerived ? "Fixture.Plugin.MyImpl" : "Game2.Fixture.ThingImpl", problem.Detail);
            Assert.IsType<TypeLoadException>(RuntimeFailure(game, makeBox));
            return;
        }

        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, makeBox);
    }

    [Fact]
    public void ExplicitOverrideOfAGameVirtualThatBecameSealedIsReported()
    {
        SyntheticAssemblies.WritePlugin(_pluginDir, new GameShape(), extras: new PluginShape { ExplicitHook = true });
        Assert.True(CheckAgainst(new GameShape(), "v1-explicit-hook").Passed);
        const string game = "v2-hook-sealed";
        var problem = Single(CheckAgainst(new GameShape { HookAccess = MethodAttributes.Public | MethodAttributes.Final }, game), ProblemKind.OverridesSealed);
        Assert.Equal("Game2.Fixture.Base::Hook", problem.Target);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin => MyThing(plugin)));
    }

    [Fact]
    public void PluginGenericMethodConstraintOnItsOwnParameterIsProvenForAGameStruct()
    {
        // Same<T>() where T : IEquatable<T>, called as Same<Pod>(): the constraint names T itself (!!0).
        const string game = "v1-pod";
        var report = CheckAgainst(new GameShape(), game);
        Assert.True(report.Passed, string.Join("; ", report.Problems));
        WithSyntheticPlugin(game, plugin => plugin.GetType("Fixture.Plugin.PluginUser", throwOnError: true)!.GetMethod("UsePod")!.Invoke(null, null));
    }

    [Fact]
    public void GameClassThatBecameAStructIsASignatureMismatch()
    {
        const string game = "v2-token-struct";
        var problem = Single(CheckAgainst(new GameShape { TokenIsStruct = true }, game), ProblemKind.SignatureMismatch);
        Assert.Equal("Game2.Fixture.Token", problem.Target);
        Assert.Contains("uses it as a class", problem.Detail);
        Assert.IsType<TypeLoadException>(RuntimeFailure(game, plugin =>
            plugin.GetType("Fixture.Plugin.PluginUser", throwOnError: true)!.GetMethod("TakeToken")!.Invoke(null, [null])));
    }

    [Fact]
    public void FrameworkAssembliesAreNotGameAssemblies()
    {
        Assert.True(CompatChecker.IsFramework("System.Runtime"));
        Assert.True(CompatChecker.IsFramework("System.Private.CoreLib"));
        Assert.True(CompatChecker.IsFramework("netstandard"));
        Assert.False(CompatChecker.IsFramework("VRage.Library"));
        Assert.False(CompatChecker.IsFramework("Game2.Simulation"));
        Assert.False(CompatChecker.IsFramework("Avalonia.Base"));
    }
}
