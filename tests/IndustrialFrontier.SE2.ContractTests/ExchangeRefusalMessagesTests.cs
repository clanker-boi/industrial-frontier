using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

public sealed class ExchangeRefusalMessagesTests
{
    public static TheoryData<LedgerCommandRefusal> LedgerRefusals =>
        new(Enum.GetValues<LedgerCommandRefusal>().Where(value => value != LedgerCommandRefusal.None));

    public static TheoryData<FixtureRefusal> FixtureRefusals =>
        new(Enum.GetValues<FixtureRefusal>().Where(value => value != FixtureRefusal.None));

    [Theory]
    [MemberData(nameof(LedgerRefusals))]
    public void LedgerRefusalsHavePlayerMessages(LedgerCommandRefusal refusal)
    {
        var detail = refusal switch
        {
            LedgerCommandRefusal.DomainRejected => "Price rose above your limit.",
            LedgerCommandRefusal.FixtureRejected => nameof(FixtureRefusal.InsufficientUnits),
            _ => null
        };
        var message = ExchangeRefusalMessages.ForLedger(refusal, detail);
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.NotEqual(ExchangeRefusalMessages.ForLedger((LedgerCommandRefusal)(-1)), message);
    }

    [Theory]
    [MemberData(nameof(FixtureRefusals))]
    public void Adr008PreflightRefusalsHavePlayerMessages(FixtureRefusal refusal)
    {
        var message = ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.FixtureRejected, refusal.ToString());
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.NotEqual(ExchangeRefusalMessages.ForPreflight(null), message);
    }

    [Theory]
    [InlineData("StationExchange.cs", "public static string? CheckOrder(", "public static void Validate(", 22)]
    [InlineData("FrontierMarket.cs", "public static FrontierQuote Quote(", "public static FrontierResult Trade(", 4)]
    [InlineData("FixtureExchange.cs", "public static string? CheckIntent(", "public static FixtureReceipt Uncertain(", 14)]
    public void EveryCoreRefusalLiteralHasPlayerGuidance(string file, string firstMethod, string followingMethod, int minimum)
    {
        // These Core contracts return strings. Enumerate the return literals in the fallible methods so a
        // new reason needs a player message even if no earlier test fixture happens to trigger it.
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "IndustrialFrontier.Core", file));
        var start = source.IndexOf(firstMethod, StringComparison.Ordinal);
        var end = source.IndexOf(followingMethod, start, StringComparison.Ordinal);
        var reasons = Regex.Matches(source[start..end], """\breturn\s+(?:(?:Reject|new)?\([^;]*?)?\$?"(?<reason>[^"\r\n]+)"\s*\)*;""")
            .Select(match => match.Groups["reason"].Value
                .Replace("{FrontierMarket.MaxUnitsPerTrade}", FrontierMarket.MaxUnitsPerTrade.ToString(), StringComparison.Ordinal)
                .Replace("{MaxUnitsPerTrade}", FrontierMarket.MaxUnitsPerTrade.ToString(), StringComparison.Ordinal)
                .Replace("{MaxUnits}", FixtureExchange.MaxUnits.ToString(), StringComparison.Ordinal))
            .Distinct().ToArray();
        Assert.True(reasons.Length >= minimum, $"Found only {reasons.Length} refusal messages in {file}.");
        foreach (var reason in reasons)
        {
            var message = ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.DomainRejected, reason);
            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.True(message != ExchangeRefusalMessages.ForDomain(null), $"No player message for: {reason}");
        }
    }

    [Fact]
    public void UnknownDiagnosticsStayPrivateAndUncertainOrdersAreNotRetried()
    {
        const string nativeDiagnostic = "nativeException: inventory implementation detail";
        Assert.Null(ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.None));
        Assert.Equal(ExchangeRefusalMessages.ForDomain(null), ExchangeRefusalMessages.ForDomain(nativeDiagnostic));
        Assert.Equal(ExchangeRefusalMessages.ForPreflight(null), ExchangeRefusalMessages.ForPreflight(nativeDiagnostic));
        var uncertain = ExchangeRefusalMessages.ForLedger(LedgerCommandRefusal.FixtureUncertain, nativeDiagnostic);
        Assert.Contains("quarantined", uncertain);
        Assert.Contains("do not retry", uncertain);
        Assert.DoesNotContain(nativeDiagnostic, uncertain);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "IndustrialFrontier.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Industrial Frontier checkout not found.");
    }
}
