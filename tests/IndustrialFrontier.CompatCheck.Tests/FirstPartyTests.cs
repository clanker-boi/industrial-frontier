using Xunit;

namespace IndustrialFrontier.CompatCheck.Tests;

/// <summary>
/// A checked DLL that references our own sibling assembly (as the Dev LedgerDriver references the plugin): the
/// sibling resolves beside it, game references are still checked strictly, and a missing sibling still fails.
/// </summary>
public sealed class FirstPartyTests : IDisposable
{
    private static readonly GameShape Constrained = new() { HolderRequiresThing = true };
    private static readonly string[] Sibling = [SyntheticAssemblies.SiblingName];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "if-compat-first-party-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private CompatReport Check(GameShape game, IEnumerable<string>? firstParty, bool withSibling = true, Action<string>? alterDriverDir = null,
        bool directInterface = false)
    {
        var driverDir = Path.Combine(_root, "driver");
        SyntheticAssemblies.WriteFirstPartyDriver(driverDir, Constrained, withSibling, directInterface);
        alterDriverDir?.Invoke(driverDir);
        var gameDir = Path.Combine(_root, "game");
        SyntheticAssemblies.WriteGame(gameDir, game);
        using var checker = new CompatChecker(gameDir, firstParty);
        return checker.Check(Path.Combine(driverDir, SyntheticAssemblies.DriverName + ".dll"));
    }

    private static string Describe(CompatReport report) =>
        string.Join("; ", report.Problems.Select(p => $"{p.Kind} {p.Target}: {p.Detail}"));

    [Fact]
    public void FirstPartyTypeArgumentSatisfiesAGameConstraintThroughItsGameBase()
    {
        var report = Check(Constrained, Sibling);
        Assert.True(report.Passed, Describe(report));
        Assert.Equal(Sibling, report.FirstParty);
        // Only the game assembly is counted and checked; the sibling is not a game assembly.
        Assert.Equal([SyntheticAssemblies.GameName], report.Assemblies.Select(a => a.Name));
    }

    [Fact]
    public void WithoutTheFirstPartyListingTheSameArgumentStaysUnproven()
    {
        var report = Check(Constrained, firstParty: []);
        var problem = Assert.Single(report.Problems);
        Assert.Equal(ProblemKind.ConstraintMismatch, problem.Kind);
        Assert.Contains("cannot prove", problem.Detail);
        Assert.Empty(report.FirstParty);
    }

    [Fact]
    public void AMissingFirstPartyAssemblyFails()
    {
        var report = Check(Constrained, Sibling, withSibling: false);
        Assert.False(report.Passed);
        var missing = Assert.Single(report.Problems, p => p.Kind == ProblemKind.MissingAssembly);
        Assert.Equal(SyntheticAssemblies.SiblingName, missing.Assembly);
        Assert.Contains("first-party assembly not beside the plugin", missing.Detail);
        // Its type cannot be followed either: the constraint stays unproven rather than passing.
        Assert.Contains(report.Problems, p => p.Kind == ProblemKind.ConstraintMismatch);
    }

    [Fact]
    public void AFirstPartyFileThatIsNotThatAssemblyFails()
    {
        var report = Check(Constrained, Sibling, alterDriverDir: dir =>
            File.WriteAllBytes(Path.Combine(dir, SyntheticAssemblies.SiblingName + ".dll"), [0x4D, 0x5A, 0, 0]));
        Assert.False(report.Passed);
        Assert.Contains(report.Problems, p => p.Kind == ProblemKind.MissingAssembly && p.Assembly == SyntheticAssemblies.SiblingName
            && p.Detail.Contains("not a managed assembly", StringComparison.Ordinal));
    }

    [Fact]
    public void AManagedFirstPartyFileWithAnotherAssemblyNameFails()
    {
        var report = Check(Constrained, Sibling, alterDriverDir: dir => File.Copy(
            Path.Combine(dir, SyntheticAssemblies.DriverName + ".dll"), Path.Combine(dir, SyntheticAssemblies.SiblingName + ".dll"), overwrite: true));
        Assert.False(report.Passed);
        Assert.Contains(report.Problems, p => p.Kind == ProblemKind.MissingAssembly && p.Assembly == SyntheticAssemblies.SiblingName);
    }

    [Fact]
    public void AGameInterfaceTheFirstPartyTypeImplementsItselfSatisfiesTheConstraint()
    {
        var report = Check(Constrained, Sibling, directInterface: true);
        Assert.True(report.Passed, Describe(report));
    }

    [Fact]
    public void AGameChangeBehindTheFirstPartyTypeStillFails()
    {
        var report = Check(Constrained with { ThingImplDropsThing = true }, Sibling);
        var problem = Assert.Single(report.Problems);
        Assert.Equal(ProblemKind.ConstraintMismatch, problem.Kind);
        Assert.Equal("Game2.Fixture.Holder`1", problem.Target);
        Assert.Contains(SyntheticAssemblies.SiblingName + ".SiblingThing", problem.Detail);
    }

    [Fact]
    public void GameMembersTheDriverUsesAreStillChecked()
    {
        var report = Check(Constrained with { WithX = false }, Sibling);
        var problem = Assert.Single(report.Problems);
        Assert.Equal(ProblemKind.MissingMember, problem.Kind);
        Assert.Equal("Game2.Fixture.Widget::X", problem.Target);
    }

    [Fact]
    public void AFirstPartyNameTheGameBuildHasIsCheckedAsTheGame()
    {
        var report = Check(Constrained with { WithX = false }, [SyntheticAssemblies.SiblingName, SyntheticAssemblies.GameName]);
        Assert.Equal("Game2.Fixture.Widget::X", Assert.Single(report.Problems, p => p.Kind == ProblemKind.MissingMember).Target);
        Assert.DoesNotContain(SyntheticAssemblies.GameName, report.FirstParty);
    }

    [Fact]
    public void TheDefaultFirstPartyAssembliesAreThePluginAndCore()
    {
        Assert.Equal(["IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.Core"], CompatChecker.DefaultFirstParty);
    }
}
