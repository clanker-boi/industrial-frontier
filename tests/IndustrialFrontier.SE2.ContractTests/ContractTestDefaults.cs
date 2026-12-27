using System.Reflection;
using System.Runtime.CompilerServices;
using IndustrialFrontier.SE2.Plugin;
using Keen.VRage.Core.Game.Systems;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// Process-wide defaults for the contract test assembly. Every ledger component a test activates subscribes an
/// economy tick source. A real 2 s <see cref="TimerPeriodicSource"/> is never disposed by the tests: its timer thread
/// would enqueue into whichever engine double <c>Singleton&lt;VRageCore&gt;.Instance</c> holds later, racing a later
/// test's own queue and counts. So the contract build requires a source, and this one never fires. Tests that want ticks drive <see cref="TimerPeriodicSource.Subscription.QueueOnce()"/>
/// by hand or install their own fake, and restore this default afterwards.
/// </summary>
internal static class ContractTestDefaults
{
    internal static IEconomyPeriodicSource ManualPeriodicSource(Session server) =>
        new TimerPeriodicSource(server, Timeout.InfiniteTimeSpan);

    [ModuleInitializer]
    internal static void Install()
    {
        RestorePeriodicSource();
        // The Enable flow writes settings.json: tests must never touch this machine's real mod folder.
        PlayerDiagnostics.Paths = new IndustrialFrontier.SE2.DiagnosticsPaths(
            Path.Combine(Path.GetTempPath(), "if-contract-" + Environment.ProcessId));
    }

    internal static void RestorePeriodicSource() => LedgerSessionComponent.ContractPeriodicSource = ManualPeriodicSource;
}

[Collection("Isolated ledger runtime")]
public sealed class ContractTestDefaultsTests
{
    [Fact]
    public void LedgerComponentsInTheTestAssemblyNeverStartARealTickTimer()
    {
        var factory = LedgerSessionComponent.ContractPeriodicSource;
        Assert.NotNull(factory);
        var source = Assert.IsType<TimerPeriodicSource>(factory(new Session()));
        var interval = typeof(TimerPeriodicSource).GetField("interval", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(interval); // TimerPeriodicSource.interval renamed? Update this test.
        Assert.Equal(Timeout.InfiniteTimeSpan, (TimeSpan)interval.GetValue(source)!);
    }

    [Fact]
    public void WithoutAnInstalledSourceTheContractBuildRefusesInsteadOfStartingTheRealTimer()
    {
        var create = typeof(LedgerSessionComponent).GetMethod("CreatePeriodicSource", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(create); // LedgerSessionComponent.CreatePeriodicSource renamed? Update this test.
        try
        {
            LedgerSessionComponent.ContractPeriodicSource = _ => null;
            var thrown = Assert.Throws<TargetInvocationException>(() => create.Invoke(null, [new Session()]));
            Assert.IsType<InvalidOperationException>(thrown.InnerException);
        }
        finally { ContractTestDefaults.RestorePeriodicSource(); }
    }
}
