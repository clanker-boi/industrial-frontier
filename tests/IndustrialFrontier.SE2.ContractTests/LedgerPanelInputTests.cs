using System.Text.RegularExpressions;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// Input routing policy for the panel screen (owner visible check of the 8c099bf candidate, game 4.0.0.3169: the mouse
/// wheel over the panel changed the toolbar selection instead of scrolling the panel). In SE2 the HUD toolbar screen owns
/// an input context on an input layer above the UI layer, so AllowsInputBelowUI = false does not stop it; only a screen
/// with AllowsInputFromLowerScreens = false makes the screen manager deactivate the contexts of the screens below it.
/// The view model needs the game's screen types, which the contract tests do not have, so this is checked from source.
/// </summary>
public sealed class LedgerPanelInputTests
{
    private static readonly string Screen = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "LedgerPanelScreen.cs"));

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }

    // The body of the LedgerPanelViewModel constructor, comments removed.
    private static string ViewModelConstructor()
    {
        var start = Screen.IndexOf("internal LedgerPanelViewModel(", StringComparison.Ordinal);
        Assert.True(start >= 0, "LedgerPanelViewModel constructor not found.");
        var open = Screen.IndexOf('{', start);
        var close = Screen.IndexOf("\n    }", open, StringComparison.Ordinal);
        Assert.True(open > start && close > open, "LedgerPanelViewModel constructor body not found.");
        return Regex.Replace(Screen[(open + 1)..close], @"//[^\r\n]*", string.Empty);
    }

    [Fact]
    public void ThePanelTakesTheMouseWheelFromTheToolbarAndGameplay()
    {
        var body = ViewModelConstructor();
        // Blocks screens below (the HUD toolbar's wheel handler) while the panel is open.
        Assert.Matches(@"(?m)^\s*AllowsInputFromLowerScreens\s*=\s*false\s*;", body);
        // Blocks gameplay input layers under the UI layer, and wants the UI's mouse and navigation input.
        Assert.Matches(@"(?m)^\s*AllowsInputBelowUI\s*=\s*false\s*;", body);
        Assert.Matches(@"(?m)^\s*NeedsGeneralUIInput\s*=\s*true\s*;", body);
        Assert.DoesNotMatch(@"AllowsInputFromLowerScreens\s*=\s*true", Screen);
        Assert.DoesNotMatch(@"AllowsInputBelowUI\s*=\s*true", Screen);
    }
}

/// <summary>The PanelInput probe (Ui "Input") runs only in a fresh EmptyWorld with both panel flags and no save.</summary>
public sealed class LedgerPanelInputConfigTests
{
    [Fact]
    public void InputProbeNeedsBothPanelFlagsAndNoSave()
    {
        string[] empty = ["-allowMultiple", "-hiddenWindow", "-startContent:EmptyWorld", "-appData:" + Path.Combine(Path.GetTempPath(), "appdata")];
        var own = "IF-R00-" + Guid.NewGuid().ToString("N");
        Assert.Equal("Input", IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.UiInput);
        Assert.True(IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.IsValidUi(empty, "Input", "1", 0, false, false, null, null, null, "1"));
        Assert.False(IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.IsValidUi(empty, "Input", "1", 0, false, false, null, null, null, null));
        Assert.False(IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.IsValidUi(empty, "Input", null, 0, false, false, null, null, null, "1"));
        Assert.False(IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.IsValidUi(empty, "Input", "1", 0, false, false, own, null, null, "1"));
        Assert.False(IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.IsValidUi(empty, "Input", "1", 1, false, true, null, null, null, "1"));
        Assert.False(IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.IsValidUi(["-start:" + own], "Input", "1", 0, false, false, null, null, null, "1"));
        Assert.True(IndustrialFrontier.SE2.LedgerDriver.LedgerDriverConfig.IsValidFrameHistory("Input", false));
    }
}
