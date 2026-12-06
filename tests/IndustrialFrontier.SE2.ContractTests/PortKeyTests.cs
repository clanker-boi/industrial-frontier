using System.Globalization;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>R01 N1b: the port key codec. One canonical string per address, invariant culture, stable rounding.</summary>
public sealed class PortKeyTests
{
    private static readonly Guid Crate = new("f34dca2c-ce6c-480f-9fcb-961ba22ff805");
    private const string Key = "port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0";

    [Fact]
    public void FormatsTheDocumentedShapeAndRoundTrips()
    {
        var key = PortKey.TryFormat(8309.2, -10000.3, -276971.7, -26, 16, 31, Crate, 0);
        Assert.Equal(Key, key);
        Assert.True(PortKey.TryParse(key, out var address));
        Assert.Equal(new PortAddress(8309, -10000, -276972, -26, 16, 31, Crate, 0), address);
        Assert.Equal(key, PortKey.Format(address));
        // A ledger key: within the 256-char opaque rule, no white space.
        Assert.True(key!.Length <= StationExchange.MaxKeyLength);
        Assert.DoesNotContain(key, char.IsWhiteSpace);
    }

    [Fact]
    public void TheExtremesRoundTrip()
    {
        var max = new PortAddress(PortKey.MaxGridMeters, -PortKey.MaxGridMeters, 0, int.MinValue, int.MaxValue, 0,
            Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), PortKey.MaxSlot);
        var key = PortKey.Format(max);
        Assert.NotNull(key);
        Assert.True(key!.Length <= StationExchange.MaxKeyLength);
        Assert.True(PortKey.TryParse(key, out var parsed));
        Assert.Equal(max, parsed);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("sv-SE")] // U+2212 minus sign
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("hi-IN")]
    public void TheKeyIsCultureInvariant(string culture)
    {
        var saved = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var key = PortKey.TryFormat(8309.2, -10000.3, -276971.7, -26, 16, 31, Crate, 0);
            Assert.Equal(Key, key);
            Assert.True(PortKey.TryParse(Key, out var address));
            Assert.Equal(-276972, address.GridZ);
            Assert.Equal(Key, PortKey.Format(address));
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = saved; }
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.5)]
    [InlineData(-0.5)]
    [InlineData(2.5)]
    [InlineData(-2.5)]
    [InlineData(1234.5)]
    [InlineData(0.4995)]  // within 1 mm of the edge
    [InlineData(-0.5009)]
    [InlineData(1e12 + 1)] // out of range
    [InlineData(1000000000000.6)]
    [InlineData(-1e13)]
    public void AGridCoordinateWithoutAStableRoundingIsRefused(double coordinate)
    {
        Assert.Null(PortKey.TryFormat(coordinate, 0, 0, 0, 0, 0, Crate, 0));
        Assert.Null(PortKey.TryFormat(0, coordinate, 0, 0, 0, 0, Crate, 0));
        Assert.Null(PortKey.TryFormat(0, 0, coordinate, 0, 0, 0, Crate, 0));
    }

    [Theory]
    [InlineData(0.4989, "0")]
    [InlineData(0.5011, "1")]
    [InlineData(-0.4989, "0")] // never "-0"
    [InlineData(-0.5011, "-1")]
    [InlineData(-0.0, "0")]
    [InlineData(2.4989, "2")]
    [InlineData(-2.5011, "-3")]
    [InlineData(999999999999.4, "999999999999")]
    [InlineData(1000000000000.4, "1000000000000")] // the range applies to the rounded metre
    [InlineData(-1000000000000.4, "-1000000000000")]
    public void JustOutsideTheEdgeRoundsToTheNearestMetre(double coordinate, string expected)
    {
        var key = PortKey.TryFormat(coordinate, 0, 0, 0, 0, 0, Crate, 0);
        Assert.Equal($"port1/{expected},0,0/0,0,0/{Crate:D}/0", key);
    }

    [Fact]
    public void AnEmptyDefinitionOrASlotOutOfRangeIsRefused()
    {
        Assert.Null(PortKey.TryFormat(0, 0, 0, 0, 0, 0, Guid.Empty, 0));
        Assert.Null(PortKey.TryFormat(0, 0, 0, 0, 0, 0, Crate, -1));
        Assert.Null(PortKey.TryFormat(0, 0, 0, 0, 0, 0, Crate, PortKey.MaxSlot + 1));
        Assert.Null(PortKey.Format(new PortAddress(long.MinValue, 0, 0, 0, 0, 0, Crate, 0)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("port2/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("PORT1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("grid[1052@8309,-10000,-276972]/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")] // the old key, with a block count
    [InlineData("port1/1052@8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/8309,-10000/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/8309,-10000,-276972,1/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0/")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0 ")]
    [InlineData(" port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/8309, -10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/+8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/08309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/-0,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/8309.0,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/8309,-10000,-276972/-26,-0,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/8309,−10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")] // U+2212
    [InlineData("port1/٨٣٠٩,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")] // Arabic-Indic digits
    [InlineData("port1/8309,-10000,-276972/-26,16,31/F34DCA2C-CE6C-480F-9FCB-961BA22FF805/0")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/{f34dca2c-ce6c-480f-9fcb-961ba22ff805}/0")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/f34dca2cce6c480f9fcb961ba22ff805/0")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/00000000-0000-0000-0000-000000000000/0")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/00")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/-1")]
    [InlineData("port1/8309,-10000,-276972/-26,16,31/f34dca2c-ce6c-480f-9fcb-961ba22ff805/256")]
    [InlineData("port1/1000000000001,0,0/0,0,0/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/0,0,0/2147483648,0,0/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0")]
    [InlineData("port1/0,0,0/0,0,0/f34dca2c-ce6c-480f-9fcb-961ba22ff805/0\n")]
    public void MalformedKeysAreRefused(string? key)
    {
        Assert.False(PortKey.TryParse(key, out var address));
        Assert.Equal(default, address);
    }
}
