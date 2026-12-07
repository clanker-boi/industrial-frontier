using System.Globalization;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class LedgerPanelViewTests
{
    [Fact]
    public void MissingLedgerShowsInitializeInstructionAndKeepsBothCommandsAvailableToHost()
    {
        var state = new LedgerSessionState(isServer: true);
        state.Init(string.Empty);

        var view = LedgerPanelView.Format(state.Capture(), "Command refused. Uninitialized.", commandsAllowed: true);

        Assert.Equal("Uninitialized", view.Mode);
        Assert.Equal("—", view.Revision);
        Assert.Equal("—", view.Station);
        Assert.Equal("—", view.Balances);
        Assert.StartsWith("Initialize required.", view.Warning);
        Assert.Contains("load a save made with it", view.Warning);
        Assert.Equal("Command refused. Uninitialized.", view.Status);
        Assert.True(view.CommandsAllowed);
    }

    [Fact]
    public void ActiveViewFormatsStationBalancesAndRevisionWithInvariantNumbers()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var view = LedgerPanelView.Format(ActiveSnapshot(), "Advanced one simulation tick.", commandsAllowed: true);

            Assert.Equal("Active", view.Mode);
            Assert.Equal("4", view.Revision);
            Assert.Equal("Quarry Exchange · stock 300/1000", view.Station);
            Assert.Equal("Player credits 12.50 · cargo 0/100 · station credits 10000.00 · tick 3", view.Balances);
            Assert.Empty(view.Warning);
            Assert.Equal("Advanced one simulation tick.", view.Status);
            Assert.True(view.CommandsAllowed);
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    [Theory]
    [InlineData("Ledger commands are disabled in multiplayer.")]
    [InlineData("Ledger commands are disabled on listen servers.")]
    [InlineData("Ledger commands are disabled on dedicated servers.")]
    public void ReadOnlyAuthorityRetainsLedgerValuesAndExplainsWhyCommandsAreDisabled(string reason)
    {
        var view = LedgerPanelView.Format(ActiveSnapshot(), null, commandsAllowed: false, refusalReason: reason);

        Assert.Equal("Active", view.Mode);
        Assert.Equal("4", view.Revision);
        Assert.Equal(reason, view.Warning);
        Assert.Empty(view.Status);
        Assert.False(view.CommandsAllowed);
    }

    [Fact]
    public void UnreadableSaveRetainsItsWarningAlongsideAuthorityRefusal()
    {
        var state = new LedgerSessionState(isServer: true);
        state.Init("{unreadable}");
        const string reason = "Ledger commands are disabled in multiplayer.";

        var snapshot = state.Capture();
        var view = LedgerPanelView.Format(snapshot, null, commandsAllowed: false, refusalReason: reason);

        Assert.Equal("Rejected", view.Mode);
        Assert.Contains(LedgerMessages.Rejected, view.Warning);
        Assert.Contains(reason, view.Warning);
        Assert.False(view.CommandsAllowed);
        Assert.False(LedgerPanelView.Format(snapshot, null, commandsAllowed: true).CommandsAllowed);
    }

    [Fact]
    public void InitializeIsShownOnlyWhileTheLedgerIsUninitialized()
    {
        // v0.2.0 hands-on check: the Ledger tab offered Initialize on an Active ledger, where it can only be refused.
        var uninitialized = new LedgerSessionState(isServer: true);
        uninitialized.Init(string.Empty);
        Assert.True(LedgerPanelView.Format(uninitialized.Capture(), null, commandsAllowed: true).InitializeShown);
        Assert.True(LedgerPanelView.Format(uninitialized.Capture(), null, commandsAllowed: false).InitializeShown);

        var active = LedgerPanelView.Format(ActiveSnapshot(), null, commandsAllowed: true);
        Assert.False(active.InitializeShown);
        Assert.True(active.CommandsAllowed); // Advance stays available
        Assert.False(LedgerPanelView.Format(null, null, commandsAllowed: false).InitializeShown);
        var rejected = new LedgerSessionState(isServer: true);
        rejected.Init("{unreadable}");
        Assert.False(LedgerPanelView.Format(rejected.Capture(), null, commandsAllowed: true).InitializeShown);
    }

    [Fact]
    public void AdvanceOneTickIsADevOnlyDebugControl()
    {
        // It consumes station stock and moves prices outside the economy clock: never offered in the Player build.
        var player = LedgerPanelView.Format(ActiveSnapshot(), null, commandsAllowed: true, debugAdvance: false);
        Assert.False(player.AdvanceShown);
        Assert.True(player.CommandsAllowed);
        Assert.True(LedgerPanelView.Format(ActiveSnapshot(), null, commandsAllowed: true, debugAdvance: true).AdvanceShown);
        // These contract tests compile with IF_DEV_HOOKS (the Dev value); the Player value is pinned by source.
        Assert.True(LedgerPanelView.DebugAdvance);
        var source = File.ReadAllText(Path.Combine(ExchangeBindingTests.Repo(), "src", "IndustrialFrontier.SE2.Plugin",
            "LedgerPanelView.cs")).Replace("\r\n", "\n");
        Assert.Contains("#if IF_DEV_HOOKS\n    public const bool DebugAdvance = true;\n#else\n    public const bool DebugAdvance = false;\n#endif", source);
        var screen = File.ReadAllText(Path.Combine(ExchangeBindingTests.Repo(), "src", "IndustrialFrontier.SE2.Plugin",
            "LedgerPanelScreen.cs")).Replace("\r\n", "\n");
        Assert.Contains("advance.IsEnabled = view.CommandsAllowed && view.AdvanceShown;\n            advance.IsVisible = view.AdvanceShown;", screen);
        Assert.Contains("if (action == LedgerHostAction.Advance && !displayed.View.AdvanceShown) return;", screen);
    }

    [Fact]
    public void MissingSessionHasAnExplicitReadOnlyState()
    {
        var view = LedgerPanelView.Format(null, null, commandsAllowed: false);

        Assert.Equal("Unloaded", view.Mode);
        Assert.Equal("—", view.Revision);
        Assert.Contains("unavailable", view.Warning);
        Assert.False(view.CommandsAllowed);
    }

    private static LedgerSnapshot ActiveSnapshot()
    {
        var state = new LedgerSessionState(isServer: true);
        var world = WorldLedger.Create(4, FrontierState.Fixture() with { Credits = 12.50m, Tick = 3 });
        Assert.Equal(WorldLedgerDecodeStatus.Valid, state.Init(WorldLedgerCodec.Encode(world)));
        return state.Capture();
    }
}
