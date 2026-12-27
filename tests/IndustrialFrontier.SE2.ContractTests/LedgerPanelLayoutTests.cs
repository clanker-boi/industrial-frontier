using System.Reflection;
using System.Text.RegularExpressions;
using IndustrialFrontier.SE2.Plugin;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// Layout policy for the panel screen (owner in-game check, 2026-12-05: the mouse wheel did not scroll, and some
/// button text was too large for its button). The screen itself needs Avalonia and the game's screen types, which the
/// contract tests do not have, so its structure is checked from source and its sizes and scroll arithmetic from
/// <see cref="LedgerPanelLayout"/>.
/// </summary>
public sealed class LedgerPanelLayoutTests
{
    private static readonly string Screen = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "LedgerPanelScreen.cs"));

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }

    [Fact]
    public void ConfirmingLocksTheDropdownsInsteadOfDisablingThemAndInitializeHidesOnceItCannotApply()
    {
        // v0.2.0 hands-on check: SE2's theme draws a disabled ComboBox as a blank grey box, so during a bind
        // confirmation the station and container were unreadable. The selection combos are locked (still showing their
        // value) instead, and a change that slips through is put back before the model sees it.
        var screen = Screen.Replace("\r\n", "\n");
        foreach (var combo in new[] { "exchangeStation", "exchangeSide", "bindStation", "bindCandidate" })
        {
            Assert.DoesNotMatch(new Regex($@"\b{combo}\.IsEnabled\s*="), screen);
            Assert.Contains($"Lock({combo}, ", screen);
            Assert.Contains($"RevertLocked({combo})", screen);
        }
        Assert.Contains("combo.IsEnabled = true;\n        combo.IsHitTestVisible = combo.Focusable = !locked;", screen);
        Assert.Contains("if (combo.IsKeyboardFocusWithin) TopLevel.GetTopLevel(combo)?.FocusManager?.ClearFocus();", screen);
        Assert.Contains("combo.DropDownOpened += (_, _) => CloseIfLocked(combo);", screen);
        Assert.InRange(LedgerPanelLayout.LockedOpacity, 0.4, 0.9);
        // Initialize stays in the tree under its name (the drivers look for it) but shows only when it can apply.
        Assert.Contains("initialize.IsVisible = view.InitializeShown;", screen);
    }

    [Fact]
    public void EveryButtonLabelFitsOnOneLineInsideThePaddedThemeContentBox()
    {
        Assert.True(LedgerPanelLayout.ButtonTextMaxWidth + 2 * LedgerPanelLayout.ButtonPaddingHorizontal <=
            LedgerPanelLayout.ThemeButtonContentMaxWidth, "Padded label box is wider than the theme content box.");
        var twoLines = LedgerPanelLayout.ButtonTextMaxLines * LedgerPanelLayout.ButtonFontSize * LedgerPanelLayout.LineHeightFactor;
        Assert.True(twoLines + 2 * LedgerPanelLayout.ButtonPaddingVertical <= LedgerPanelLayout.ThemeButtonContentMaxHeight,
            "Two label lines plus padding exceed the theme content height.");
        Assert.True(LedgerPanelLayout.ButtonMinWidth <= LedgerPanelLayout.ThemeButtonContentMaxWidth);
        Assert.Equal(LedgerPanelView.ButtonLabels.Count, LedgerPanelView.ButtonLabels.Distinct(StringComparer.Ordinal).Count());
        foreach (var label in LedgerPanelView.ButtonLabels)
        {
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.True(LedgerPanelLayout.LabelFitsButton(label),
                $"\"{label}\" needs about {LedgerPanelLayout.EstimatedTextWidth(label, LedgerPanelLayout.ButtonFontSize):0} px; the button text box is {LedgerPanelLayout.ButtonTextMaxWidth:0} px.");
        }
        Assert.False(LedgerPanelLayout.LabelFitsButton("Enable Industrial Frontier for this world"), "The label estimate is too lax.");
    }

    [Fact]
    public void EveryButtonIsMadeByTheSizedHelperFromAListedLabelConstant()
    {
        // The only Button is constructed inside ActionButton; every Button field comes from ActionButton.
        Assert.Contains("private static Button ActionButton(string name, string label) => new()", Screen);
        Assert.DoesNotMatch(@"\bnew\s+Button\b|\bButton\s+\w+\s*=\s*new\b", Screen);
        // Twenty-two field calls, the one call that makes each quantity preset, and the helper itself.
        Assert.Equal(24, Regex.Matches(Screen, @"\bActionButton\(").Count);
        Assert.Contains("ActionButton(LedgerPanelView.ExchangePresetName(units), LedgerPanelView.ExchangePresetLabel(units))", Screen);
        Assert.All(LedgerPanelView.ExchangePresets,
            units => Assert.Contains(LedgerPanelView.ExchangePresetLabel(units), LedgerPanelView.ButtonLabels));
        var calls = Regex.Matches(Screen, @"=\s*ActionButton\(([^,()]+),\s*([^()]+?)\)");
        Assert.Equal(22, calls.Count);
        var listed = LedgerPanelView.ButtonLabels.ToHashSet(StringComparer.Ordinal);
        foreach (Match call in calls)
        {
            var argument = call.Groups[2].Value.Trim();
            Assert.StartsWith("LedgerPanelView.", argument);
            var field = typeof(LedgerPanelView).GetField(argument["LedgerPanelView.".Length..], BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(field);
            Assert.Contains((string)field.GetRawConstantValue()!, listed);
        }
        // Button text is never assigned directly (it would bypass the padding, wrapping and width cap).
        Assert.DoesNotMatch(@"\bContent\s*=\s*""", Screen);
    }

    [Fact]
    public void AnAttachingScreenTakesStationAndSideFromTheModelBeforeLockingTheLists()
    {
        var station = Screen.IndexOf("if (exchangeRows[index].Station.Id == exchange.StationId) exchangeStation.SelectedIndex = index;", StringComparison.Ordinal);
        var side = Screen.IndexOf("exchangeSide.SelectedIndex = exchange.Side == TradeSide.Sell ? 1 : 0;", StringComparison.Ordinal);
        var locked = Screen.IndexOf("Lock(exchangeStation, !exchange.CanEdit);", StringComparison.Ordinal);
        Assert.True(station > 0 && side > station && locked > side);
        Assert.Matches(@"exchange\.Open\(\);\s+screen\.ApplyExchange\(exchange\);", Screen);
    }

    [Fact]
    public void TheConfirmButtonLosingFocusReleasesHeldKeys() =>
        Assert.Contains("exchangeConfirm.LostFocus += (_, _) => confirmGesture.FocusLost();", Screen, StringComparison.Ordinal);

    [Fact]
    public void NoControlUsesAFixedWidthOrHeightExceptThePanelWidth()
    {
        var fixedSizes = Regex.Matches(Screen, @"(?<![\w.])(Width|Height)\s*=\s*([^,\r\n}]+)").Select(m => m.Value.Trim()).ToArray();
        Assert.Equal(["Width = LedgerPanelLayout.PanelWidth"], fixedSizes);
        Assert.DoesNotMatch(@"\.(Width|Height)\s*=", Screen);
        var helper = Screen[Screen.IndexOf("private static Button ActionButton", StringComparison.Ordinal)..];
        helper = helper[..helper.IndexOf("};", StringComparison.Ordinal)];
        Assert.Contains("MinWidth = LedgerPanelLayout.ButtonMinWidth", helper);
        Assert.Contains("Padding = new Thickness(LedgerPanelLayout.ButtonPaddingHorizontal", helper);
        Assert.Contains("MaxWidth = LedgerPanelLayout.ButtonTextMaxWidth", helper);
        Assert.Contains("TextWrapping = TextWrapping.Wrap", helper);
        Assert.Contains("TextTrimming = TextTrimming.CharacterEllipsis", helper);
        Assert.Contains("MaxLines = LedgerPanelLayout.ButtonTextMaxLines", helper);
    }

    [Fact]
    public void CheckBoxAndHeadingTextWraps()
    {
        Assert.DoesNotMatch(@"CheckBox\s+\w+\s*=\s*new\s*\(", Screen);
        Assert.Equal(4, Regex.Matches(Screen, @"CheckBox\s+\w+\s*=\s*Option\(").Count);
        Assert.Matches(@"private static CheckBox Option\(string name, string label\) => new\(\)\s*\{[^}]*Content = new TextBlock \{ Text = label, TextWrapping = TextWrapping.Wrap \}", Screen);
        Assert.Matches(@"private static TextBlock Heading\(string text\) => new\(\)\s*\{[^}]*TextWrapping = TextWrapping.Wrap", Screen);
        Assert.Contains("private static TextBlock Field(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };", Screen);
    }

    [Fact]
    public void EveryTabIsAVerticalScrollViewerInsideTheBoundedPanel()
    {
        Assert.Single(Regex.Matches(Screen, @"new\s+TabItem\b|TabItem\s+\w+\(string header, Control content\) => new\(\)"));
        Assert.DoesNotMatch(@"new\s+TabItem\b", Screen);
        var tab = Screen[Screen.IndexOf("private static TabItem Tab(string header, Control content) => new()", StringComparison.Ordinal)..];
        tab = tab[..(tab.IndexOf("};", StringComparison.Ordinal) + 2)];
        Assert.Contains("Content = new ScrollViewer", tab);
        Assert.Contains("Content = content", tab);
        Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto", tab);
        Assert.Contains("HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled", tab);
        Assert.Contains("AllowAutoHide = false", tab);
        var tabs = Regex.Matches(Screen, @"\bTab\(""(\w+)""").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(["Ledger", "Exchange", "Diagnostics", "Settings"], tabs);
        // The tabs fill a DockPanel inside a border with a bounded height, so each ScrollViewer gets a finite height
        // and overflows (scrolls) instead of growing past the panel and being clipped.
        Assert.Contains("MaxHeight = LedgerPanelLayout.PanelMaxHeight", Screen);
        Assert.Matches(@"Child = new DockPanel\s*\{\s*Children\s*=\s*\{[\s\S]*?Dock\.Top\),\s*Docked\(Buttons\(close\), Dock\.Bottom\),\s*tabs\s*\}", Screen);
    }

    [Fact]
    public void EveryRefreshTickExpiresLostExchangeCompletionsOnTheUiThread()
    {
        var panel = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "LedgerPanel.cs"));
        var update = panel[panel.IndexOf("internal void Update(GameCoreScene? currentScene)", StringComparison.Ordinal)..];
        update = update[..update.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.Contains("OnUi(ExpireExchangeWaits);", update);
        var expire = panel[panel.IndexOf("private void ExpireExchangeWaits()", StringComparison.Ordinal)..];
        expire = expire[..expire.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.Contains("exchangeTab.Expire() | bindTab.Expire()", expire);
        Assert.Contains("live.RenderExchange()", expire);
        Assert.DoesNotMatch(@"new\s+(System\.Threading\.)?Timer\b|new\s+Thread\b|DispatcherTimer", panel);
    }

    [Fact]
    public void SaveBugReportIsNearTheTopOfTheDiagnosticsTab()
    {
        var diagnostics = Screen[Screen.IndexOf("Tab(\"Diagnostics\"", StringComparison.Ordinal)..];
        diagnostics = diagnostics[..diagnostics.IndexOf("Tab(\"Settings\"", StringComparison.Ordinal)];
        var save = diagnostics.IndexOf("Buttons(saveReport)", StringComparison.Ordinal);
        Assert.True(save > 0);
        Assert.True(diagnostics.IndexOf("Heading(\"Bug report\")", StringComparison.Ordinal) is >= 0 and var heading && heading < save);
        Assert.True(save < diagnostics.IndexOf("Heading(\"Ledger (read only)\")", StringComparison.Ordinal));
        Assert.True(save < diagnostics.IndexOf("Heading(\"Logging\")", StringComparison.Ordinal));
    }

    [Fact]
    public void TheScreenScrollsTheOpenTabForWheelEventsNothingElseConsumed()
    {
        Assert.Contains("AddHandler(PointerWheelChangedEvent, OnWheelTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);", Screen);
        Assert.Contains("AddHandler(PointerWheelChangedEvent, OnWheelBubble, RoutingStrategies.Bubble, handledEventsToo: true);", Screen);
        Assert.Contains("private ScrollViewer? OpenTabScroller() => (tabs.SelectedItem as TabItem)?.Content as ScrollViewer;", Screen);
        var bubble = Screen[Screen.IndexOf("private void OnWheelBubble", StringComparison.Ordinal)..];
        bubble = bubble[..bubble.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.Contains("State != ScreenLifetimeState.Open", bubble);
        Assert.Contains("target.Offset.Y != wheelStart", bubble);
        Assert.Contains("FindAncestorOfType<TextBox>", bubble);
        Assert.Contains("LedgerPanelLayout.WheelOffset(target.Offset.Y, e.Delta.Y, target.Extent.Height, target.Viewport.Height)", bubble);
        Assert.Contains("e.Handled = true;", bubble);
    }

    [Theory]
    [InlineData(0, -1, 1000, 400, 50)]      // one notch down
    [InlineData(100, 1, 1000, 400, 50)]     // one notch up
    [InlineData(0, 1, 1000, 400, 0)]        // already at the top
    [InlineData(580, -1, 1000, 400, 600)]   // clamped at the bottom
    [InlineData(0, -3, 1000, 400, 150)]     // several notches in one event
    [InlineData(0, -1, 400, 400, 0)]        // content fits: no movement
    [InlineData(0, -1, 300, 400, 0)]
    [InlineData(700, 0, 1000, 400, 600)]    // content shrank under the offset
    [InlineData(100, double.NaN, 1000, 400, 100)]
    [InlineData(100, double.PositiveInfinity, 1000, 400, 100)]
    public void WheelOffsetStepsAndClampsToTheScrollableRange(double offset, double delta, double extent, double viewport, double expected) =>
        Assert.Equal(expected, LedgerPanelLayout.WheelOffset(offset, delta, extent, viewport));
}
