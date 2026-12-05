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
        var problem = Single(CheckAgainst(new GameShape { XInternal = true }, "v2-x-internal"), ProblemKind.InaccessibleMember);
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
