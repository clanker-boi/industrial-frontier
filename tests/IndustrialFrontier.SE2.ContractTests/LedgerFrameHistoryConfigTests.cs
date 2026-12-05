using System.Text.Json;
using IndustrialFrontier.SE2.LedgerDriver;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// Opt-in frame-history GIFs (Test-SE2Lifecycle.ps1 -FrameHistoryGif): the config field, the Visual panel probe's guard,
/// the runner's end-of-case signal and the driver's recorder lifetime. The retail recorder (render API) and the Visual
/// probe (Avalonia) are never compiled here.
/// </summary>
public sealed class LedgerFrameHistoryConfigTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "if-gif-" + Guid.NewGuid().ToString("N"));
    private readonly string report;

    public LedgerFrameHistoryConfigTests()
    {
        Directory.CreateDirectory(dir);
        report = Path.Combine(dir, "ledger-observations.jsonl");
    }

    public void Dispose()
    {
        LedgerFrameHistories.Factory = _ => null;
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private List<JsonElement> Events() => File.Exists(report)
        ? File.ReadAllLines(report).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList()
        : [];

    [Fact]
    public void FrameHistoryParsesStrictlyAndDefaultsOff()
    {
        var run = Guid.NewGuid();
        var on = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"FrameHistory\":true}}", report);
        Assert.True(on!.FrameHistory);
        Assert.False(LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false}}", report)!.FrameHistory);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"FrameHistory\":\"yes\"}}", report));
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"FrameHistory\":true,\"Desktop\":true}}", report));
    }

    [Fact]
    public void VisualProbeNeedsBothPanelFlagsNoSaveAndFrameHistory()
    {
        string[] empty = ["-allowMultiple", "-hiddenWindow", "-startContent:EmptyWorld", "-appData:" + Path.Combine(dir, "appdata")];
        var own = "IF-R00-" + Guid.NewGuid().ToString("N");
        Assert.True(LedgerDriverConfig.IsValidUi(empty, "Visual", "1", 0, false, false, null, null, null, "1"));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Visual", "1", 0, false, false, null, null, null, null));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Visual", null, 0, false, false, null, null, null, "1"));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Visual", "1", 0, false, false, own, null, null, "1"));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "Visual", "1", 1, false, false, null, null, null, "1"));
        Assert.False(LedgerDriverConfig.IsValidUi(empty, "visual", "1", 0, false, false, null, null, null, "1"));
        Assert.False(LedgerDriverConfig.IsValidUi(["-start:" + own], "Visual", "1", 0, false, false, null, null, null, "1"));

        Assert.True(LedgerDriverConfig.IsValidFrameHistory("Visual", true));
        Assert.False(LedgerDriverConfig.IsValidFrameHistory("Visual", false));
        Assert.True(LedgerDriverConfig.IsValidFrameHistory(null, true));
        Assert.True(LedgerDriverConfig.IsValidFrameHistory(null, false));
        Assert.True(LedgerDriverConfig.IsValidFrameHistory("Panel", true));
    }

    [Fact]
    public void EndSignalCountsOnlyForThisRunAndOnlyWhenRecording()
    {
        var run = Guid.NewGuid();
        var recording = LedgerDriverConfig.ForContract(report, 0, initialize: false, runId: run, frameHistory: true);
        var quiet = LedgerDriverConfig.ForContract(report, 0, initialize: false, runId: run);
        var signal = Path.Combine(dir, LedgerDriverConfig.FrameHistorySignalName);
        Assert.False(recording.FrameHistoryEndRequested());
        File.WriteAllText(signal, Guid.NewGuid().ToString("N"));
        Assert.False(recording.FrameHistoryEndRequested());
        File.WriteAllText(signal, run.ToString("D"));
        Assert.False(recording.FrameHistoryEndRequested());
        File.WriteAllText(signal, run.ToString("N"));
        Assert.True(recording.FrameHistoryEndRequested());
        Assert.False(quiet.FrameHistoryEndRequested());
        // The end signal is not the native-save signal, and the reverse.
        Assert.False(recording.NativeSaveSignalReady());
    }

    private sealed class RecordingRecorder : ILedgerUiProbe
    {
        public int Started;
        public int Disposed;
        public void Start() => Started++;
        public void Dispose() => Disposed++;
    }

    [Fact]
    public void DriverStartsOneRecorderOnlyWhenAskedAndDisposesIt()
    {
        var recorder = new RecordingRecorder();
        var created = 0;
        LedgerFrameHistories.Factory = cfg =>
        {
            Assert.True(cfg.FrameHistory);
            created++;
            return recorder;
        };
        var off = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, 0, initialize: false));
        off.StartFrameHistory();
        off.Dispose();
        Assert.Equal(0, created);

        var on = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, 0, initialize: false, frameHistory: true));
        on.StartFrameHistory();
        Assert.Equal((1, 1, 0), (created, recorder.Started, recorder.Disposed));
        on.Dispose();
        Assert.Equal((1, 1), (recorder.Started, recorder.Disposed));
        Assert.DoesNotContain(Events(), e => e.GetProperty("phase").GetString() == "frameHistoryError");

        LedgerFrameHistories.Factory = _ => null;
        var unavailable = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, 0, initialize: false, frameHistory: true));
        unavailable.StartFrameHistory();
        unavailable.Dispose();
        var error = Assert.Single(Events(), e => e.GetProperty("phase").GetString() == "frameHistoryError");
        Assert.Equal("Unavailable", error.GetProperty("errorType").GetString());
        // Not a "*Failed" phase: an unavailable recorder never fails the case it accompanies.
        Assert.DoesNotContain(Events(), e => e.GetProperty("phase").GetString()!.EndsWith("Failed", StringComparison.Ordinal));
    }
}
