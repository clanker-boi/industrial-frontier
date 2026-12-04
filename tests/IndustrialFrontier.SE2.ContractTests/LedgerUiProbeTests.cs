using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// EDGE-017 (i): the UI probe's config guard and the frame statistics it reports. The retail probe
/// itself (Avalonia, render target, Debug Menu screen) is never compiled here.
/// </summary>
public sealed class LedgerUiProbeTests
{
    private static readonly string Report = Path.Combine(Path.GetTempPath(), "if-ui-" + Guid.NewGuid().ToString("N") + ".jsonl");

    [Fact]
    public void UiGuardNeedsTheDebugFlagAndAQuietEmptyWorldWithoutOtherDrivers()
    {
        var appData = Path.Combine(Path.GetTempPath(), "appdata");
        var own = "IF-R00-" + Guid.NewGuid().ToString("N");
        string[] Args(string start, params string[] extra) =>
            ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", start, "-appData:" + appData, .. extra];
        var empty = Args("-startContent:EmptyWorld");
        Assert.True(LedgerDriverConfig.IsValidUi(empty, null, null, 5, true, true, own, null, null));
        Assert.True(LedgerDriverConfig.IsValidUi(empty, "Probe", "1", 0, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", null, 0, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", "true", 0, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "probe", "1", 0, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Click", "1", 0, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", "1", 1, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", "1", 0, true, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", "1", 0, false, true, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", "1", 0, false, false, own, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", "1", 0, false, false, null, "Oversize", null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Probe", "1", 0, false, false, null, null, "Exercise"));
        Assert.False(LedgerDriverConfig.IsValidUi(Args("-start:" + own), "Probe", "1", 0, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(Args("-startContent:EmptyWorld", "-enableMultiplayer"), "Probe", "1", 0, false, false, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(Args("-startContent:EmptyWorld", "-ENABLEMULTIPLAYER"), "Probe", "1", 0, false, false, null, null, null));
    }

    [Fact]
    public void UiFieldParsesStrictlyAndCarriesTheAppDataRoot()
    {
        var run = Guid.NewGuid();
        var parsed = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Ui\":\"Probe\"}}", Report);
        Assert.Equal(LedgerDriverConfig.UiProbe, parsed!.Ui);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(Report)!, "appdata"), parsed.AppData);
        Assert.Null(LedgerDriverConfig.ParseForContract($"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false}}", Report)!.Ui);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Ui\":\"Probe\",\"Screenshot\":\"desktop\"}}", Report));
    }

    [Theory]
    [InlineData("Panel", "1", "1", true, true)]
    [InlineData("Panel", null, "1", true, false)]
    [InlineData("Panel", "1", null, true, false)]
    [InlineData("Panel", "1", "true", true, false)]
    [InlineData("Panel", "1", "1", false, false)]
    [InlineData("PanelAbsent", "1", null, false, true)]
    [InlineData("PanelAbsent", "1", "1", false, false)]
    [InlineData("PanelAbsent", "1", null, true, false)]
    [InlineData("Probe", "1", "1", false, false)]
    public void ModPanelProbeRequiresMatchingFlagsAndOnlyItsPositiveRunSaves(string mode, string? debugFlag,
        string? panelFlag, bool hasSave, bool accepted)
    {
        var save = hasSave ? "IF-R00-" + Guid.NewGuid().ToString("N") : null;
        Assert.Equal(accepted, LedgerDriverConfig.IsValidUi(["-startContent:EmptyWorld"], mode, debugFlag,
            0, false, false, save, null, null, panelFlag));
    }

    [Fact]
    public void FrameStatsOfABlackFrameAreZero()
    {
        var stats = LedgerPngStats.TryCompute(Png(4, 3, 3, (_, _, _) => 0, filter: 0), out var reason);
        Assert.Null(reason);
        Assert.Equal(new LedgerPngStats(4, 3, 0, 0, 0, 0), stats);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void FrameStatsDecodeEveryFilterOfAGreyPattern(byte filter)
    {
        // Left half black, right half white (RGBA): luma mean 127.5, variance 127.5^2.
        var stats = LedgerPngStats.TryCompute(Png(8, 4, 4, (x, _, c) => c == 3 ? (byte)255 : x < 4 ? (byte)0 : (byte)255, filter), out var reason);
        Assert.Null(reason);
        Assert.NotNull(stats);
        Assert.Equal((8, 4), (stats!.Width, stats.Height));
        Assert.Equal(127.5, stats.Mean, 3);
        Assert.Equal(16256.25, stats.Variance, 3);
        Assert.Equal(0, stats.MinLuma, 3);
        Assert.Equal(255, stats.MaxLuma, 3);
    }

    [Fact]
    public void FrameStatsWeighChannelsAsLuma()
    {
        var stats = LedgerPngStats.TryCompute(Png(2, 1, 3, (_, _, c) => c == 0 ? (byte)100 : (byte)0, filter: 1), out _);
        Assert.Equal(29.9, stats!.Mean, 3);
        Assert.Equal(0, stats.Variance, 3);
    }

    [Fact]
    public void FrameStatsRefuseAnythingButAWholeEightBitRgbPng()
    {
        Assert.Null(LedgerPngStats.TryCompute([], out var reason));
        Assert.Equal("NotPng", reason);
        Assert.Null(LedgerPngStats.TryCompute(new byte[64], out reason));
        Assert.Equal("NotPng", reason);
        var good = Png(4, 4, 3, (x, y, _) => (byte)(x * y), filter: 0);
        Assert.Null(LedgerPngStats.TryCompute(good.AsSpan(0, good.Length - 30), out reason));
        Assert.NotNull(reason);
        Assert.Null(LedgerPngStats.TryCompute(Png(2, 2, 3, (_, _, _) => 0, filter: 0, colorType: 0), out reason));
        Assert.StartsWith("Unsupported", reason);
        Assert.Null(LedgerPngStats.TryCompute(Png(2, 2, 3, (_, _, _) => 0, filter: 9), out reason));
        Assert.Equal("InvalidDataException", reason);
    }

    // A minimal PNG encoder: each row is filtered with the given filter from the raw pixels.
    private static byte[] Png(int width, int height, int channels, Func<int, int, int, byte> pixel, byte filter, byte? colorType = null)
    {
        var stride = width * channels;
        var raw = new byte[height, stride];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                for (var c = 0; c < channels; c++)
                    raw[y, x * channels + c] = pixel(x, y, c);
        using var scan = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            scan.WriteByte(filter);
            for (var i = 0; i < stride; i++)
            {
                int left = i >= channels ? raw[y, i - channels] : 0, up = y > 0 ? raw[y - 1, i] : 0,
                    upLeft = i >= channels && y > 0 ? raw[y - 1, i - channels] : 0;
                var predictor = filter switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => 0
                };
                scan.WriteByte((byte)(raw[y, i] - predictor));
            }
        }
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(scan.ToArray());
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = colorType ?? (byte)(channels == 4 ? 6 : 2);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        png.Write(length);
        png.Write(System.Text.Encoding.ASCII.GetBytes(type));
        png.Write(data);
        png.Write([0, 0, 0, 0]); // CRC is not checked by the stats reader
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
