using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace FlyBrain.Exploration.Tests;

/// <summary>
/// Task 0011 L1 real-brain checks (FLYBRAIN_REAL=1): the mushroom_body domain prepares within its memory budget,
/// serves its 54 channels, and a 40 ms channel drive gives a Kenyon-cell active fraction that is reported (not yet
/// asserted against the 2-10 % band; that is the L2 calibration). Values go to the gate report.
/// </summary>
public sealed class MushroomBodyRealBrainTests(ITestOutputHelper output)
{
    /// <summary>Memory budget for preparing the domain (spec estimate about 45 MB plus the annotation table).</summary>
    private const long MemoryBudgetBytes = 512L * 1024 * 1024;

    private const double DriveMillivoltsPerMs = 20.0;
    private const int DriveSteps = 400;   // 40 ms
    private const int SettleSteps = 500;  // 50 ms
    private static readonly string[] TestedGlomeruli = ["DP1m", "DM1", "DC1", "DA1", "VA2", "DL4"];
    private static readonly string Root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task Domain_PreparesWithinTheMemoryBudget_AndServesItsChannels()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        using var http = Http();
        var client = new BrainServiceClient(http);
        var stopwatch = Stopwatch.StartNew();
        var domain = await client.GetMushroomBodyDomainAsync();
        var firstCall = stopwatch.Elapsed;

        Assert.Equal(5837, domain.Summary.GetProperty("neurons").GetInt32());
        Assert.Equal(62261, domain.Summary.GetProperty("kc_mbon_pairs").GetInt32());
        Assert.Equal(229, domain.NeuronsByGroup["PN"]);
        Assert.Equal(35, domain.Compartments.Count);
        Assert.True(domain.PreflightRequiredBytes < MemoryBudgetBytes, $"preflight {domain.PreflightRequiredBytes} B");
        long? delta = domain.RssBeforeBytes is { } before && domain.RssAfterBytes is { } after ? after - before : null;
        if (delta is { } growth)
        {
            Assert.True(growth < MemoryBudgetBytes, $"service working set grew by {growth / 1048576} MiB while preparing the domain");
        }

        var channels = await client.GetMushroomBodyChannelsAsync();
        Assert.Equal(54, channels.ChannelCount);
        Assert.Equal(["DP1m", "DM1", "DC1"], channels.Channels.Take(3).Select(c => c.Glomerulus));
        Assert.Equal(229, channels.Channels.Sum(c => c.RootIds.Count));

        var text = string.Create(CultureInfo.InvariantCulture,
            $"preparation {domain.PreparationSeconds:0.0} s in the service (first API call {firstCall.TotalSeconds:0.0} s); preflight estimate {domain.PreflightRequiredBytes / 1048576.0:0.0} MiB; service working set {Mib(domain.RssBeforeBytes)} -> {Mib(domain.RssAfterBytes)} MiB (+{(delta is null ? "n/a" : (delta.Value / 1048576.0).ToString("0", CultureInfo.InvariantCulture))} MiB, budget {MemoryBudgetBytes / 1048576} MiB; peak so far {Mib(domain.PeakRssAfterBytes)} MiB)");
        output.WriteLine(text);
        GateMeasurements.Record("Mushroom-body domain preparation (5,837 neurons, 497,641 propagated pairs)", text);
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task ChannelDrive_40ms_ReportsTheKenyonCellActiveFraction()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        using var http = Http();
        var client = new BrainServiceClient(http);
        var channels = await client.GetMushroomBodyChannelsAsync();
        var session = await client.CreateSessionAsync(new CreateBrainSessionRequest { ExecutionMode = BrainExecutionMode.MushroomBody, TransmitterMode = BrainTransmitterMode.Transmitter });
        try
        {
            var layout = await client.GetFullSessionLayoutAsync(session.SessionId);
            Assert.Equal(5837, layout.Count);
            var isKc = layout.Select(entry => entry.CellClass == "Kenyon_Cell").ToArray();
            var isMbon = layout.Select(entry => entry.CellClass == "MBON").ToArray();
            var kcCount = isKc.Count(flag => flag);
            Assert.Equal(5177, kcCount);

            var lines = new List<string>();
            foreach (var glomerulus in TestedGlomeruli)
            {
                var channel = channels.Find(glomerulus) ?? throw new InvalidOperationException($"no channel {glomerulus}");
                await client.ResetSessionAsync(session.SessionId);
                var spiked = new HashSet<int>();
                var stopwatch = Stopwatch.StartNew();
                string? stop = null;
                var record = new BrainRecordRequest { EverySteps = 100, Roots = BrainRecordRoots.Session, Fields = [BrainRecordFields.Spikes] };
                try
                {
                    foreach (var (steps, stimulus) in new[] { (DriveSteps, channel.RootIds.Select(root => new BrainStimulus(root, DriveMillivoltsPerMs)).ToArray()), (SettleSteps, Array.Empty<BrainStimulus>()) })
                    {
                        var (_, recording) = await client.StepWithRecordingAsync(session.SessionId, new BrainStepRequest { Steps = steps, Stimulus = stimulus, MaxReturnedEvents = 1 }, record);
                        foreach (var frame in recording.Frames)
                        {
                            spiked.UnionWith(frame.SpikeIndices ?? []);
                        }
                    }
                }
                catch (BrainServiceException exception) when (exception.Code is "RUNAWAY_ACTIVITY" or "NUMERICAL_FAILURE")
                {
                    stop = exception.Code; // reported, never retried with other limits
                }

                var kcActive = spiked.Count(i => isKc[i]);
                var mbonActive = spiked.Count(i => isMbon[i]);
                var msPerStep = stopwatch.Elapsed.TotalMilliseconds / (DriveSteps + SettleSteps);
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"{glomerulus} ({channel.RootIds.Count} PNs): {100.0 * kcActive / kcCount:0.00} % KCs ({kcActive}/{kcCount}), MBONs {mbonActive}/96, {msPerStep:0.0} ms/step{(stop is null ? string.Empty : $", STOPPED {stop}")}");
                output.WriteLine(line);
                lines.Add(line);
                Assert.Contains(spiked, i => channel.RootIds.Contains(layout[i].RootId)); // the driven PNs spike
            }

            GateMeasurements.Record(
                $"Mushroom body, KC active fraction (first look for L2; not asserted): channel at {DriveMillivoltsPerMs.ToString(CultureInfo.InvariantCulture)} mV/ms for 40 ms + 50 ms settle, any spike in 90 ms",
                string.Join("; ", lines));
        }
        finally
        {
            await client.DeleteSessionAsync(session.SessionId);
        }
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task CalibratedOdours_AreServedForThisDomain_AndReproduceTheirKcCounts()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var artifactPath = Path.Combine(Root, "modules", "learning", "config", "mb-calibration-v1.json");
        if (!File.Exists(artifactPath))
        {
            // No calibration meets the targets yet (L2 blocked): the service answers 503 CALIBRATION_NOT_READY.
            using var plain = Http();
            var error = await Assert.ThrowsAnyAsync<BrainServiceException>(() => new BrainServiceClient(plain).GetMushroomBodyOdoursAsync());
            Assert.Equal("CALIBRATION_NOT_READY", error.Code);
            return;
        }

        using var artifact = JsonDocument.Parse(File.ReadAllText(artifactPath));
        using var http = Http();
        var client = new BrainServiceClient(http);
        var odours = await client.GetMushroomBodyOdoursAsync();
        Assert.Equal(artifact.RootElement.GetProperty("domain").GetProperty("fingerprint").GetString(), odours.DomainFingerprint);
        Assert.True(odours.OdourCount >= 15, $"{odours.OdourCount} odours"); // learning Trader: 15 states (owner decision 14)
        Assert.All(odours.Odours, odour => Assert.InRange(odour.KcFraction, 0.02, 0.10));
        Assert.True(odours.MaxJaccard <= 0.40 && odours.MeanJaccard <= 0.20);

        var session = await client.CreateSessionAsync(new CreateBrainSessionRequest { ExecutionMode = BrainExecutionMode.MushroomBody, TransmitterMode = BrainTransmitterMode.Transmitter });
        try
        {
            var layout = await client.GetFullSessionLayoutAsync(session.SessionId);
            var isKc = layout.Select(entry => entry.CellClass == "Kenyon_Cell").ToArray();
            var lines = new List<string>();
            foreach (var odour in odours.Odours.Take(3))
            {
                await client.ResetSessionAsync(session.SessionId);
                var spiked = new HashSet<int>();
                var record = new BrainRecordRequest { EverySteps = 100, Roots = BrainRecordRoots.Session, Fields = [BrainRecordFields.Spikes] };
                var stopwatch = Stopwatch.StartNew();
                foreach (var (steps, stimulus) in new[] { (odours.DriveSteps, odour.PnRootIds.Select(root => new BrainStimulus(root, odour.AmplitudeMillivoltsPerMs)).ToArray()), (odours.SettleSteps, Array.Empty<BrainStimulus>()) })
                {
                    var (_, recording) = await client.StepWithRecordingAsync(session.SessionId, new BrainStepRequest { Steps = steps, Stimulus = stimulus, MaxReturnedEvents = 1 }, record);
                    foreach (var frame in recording.Frames)
                    {
                        spiked.UnionWith(frame.SpikeIndices ?? []);
                    }
                }

                var kcActive = spiked.Count(i => isKc[i]);
                Assert.Equal(odour.KcActive, kcActive); // the same KC count as the calibration run
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"{odour.OdourId} ({string.Join("+", odour.Glomeruli)}, {odour.PnRootIds.Count} PNs, {odour.AmplitudeMillivoltsPerMs:0.##} mV/ms): {100.0 * kcActive / 5177:0.00} % KCs, {stopwatch.Elapsed.TotalSeconds:0.0} s");
                output.WriteLine(line);
                lines.Add(line);
            }

            GateMeasurements.Record(
                string.Create(CultureInfo.InvariantCulture, $"Mushroom body, calibrated odours via the .NET client ({odours.OdourCount} odours, {odours.DriveMs:0} ms drive + {odours.SettleSteps / 10} ms settle, mean/max Jaccard {odours.MeanJaccard:0.000}/{odours.MaxJaccard:0.000})"),
                string.Join("; ", lines));
        }
        finally
        {
            await client.DeleteSessionAsync(session.SessionId);
        }
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task CalibratedOdourPreset_RunsInTheExploreSandbox_WithTheCalibratedDrive()
    {
        if (!RealBrainGate.IsEnabled() || !File.Exists(Path.Combine(Root, "modules", "learning", "config", "mb-calibration-v1.json")))
        {
            return;
        }

        using var http = Http();
        var client = new BrainServiceClient(http);
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("mushroom_body");
        Assert.NotNull(session.Odours);
        var presets = ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(Root));
        var preset = session.Effective(presets.Presets.Single(p => p.Id == "calibrated-odour"));
        var odour = session.Odours!.Odours[0];
        Assert.Equal((odour.OdourId, odour.AmplitudeMillivoltsPerMs, session.Odours.DriveSteps, session.Odours.SettleSteps), (preset.Odour, preset.Amplitude, preset.PulseSteps, preset.SettleSteps));
        var plan = ExplorationPlan.Create(preset, "mushroom_body", session.ResolveStimulusRoots(preset), presets.Defaults);
        Assert.Empty(ExplorationValidator.Validate(plan, session.Limits));
        Assert.Equal(odour.PnRootIds.Order(), plan.StimulusRoots.Order());

        var result = await session.RunAsync(plan);

        Assert.Null(result.UnsafeStatus);
        Assert.Contains(result.HopsWithSpikes, hop => hop > 0);
        var learning = Assert.IsType<FlyBrain.Visualization.Viewer.LearningOverlay>(result.Run.Learning); // task 0011 L4: frozen LEARNING overlay
        Assert.Equal(35, learning.Compartments.Count);
        Assert.Equal(96, learning.Compartments.Sum(c => c.MbonRootIds.Count));
        Assert.All(learning.Compartments, c => Assert.Equal(1.0, c.MeanRatio));
        var record = string.Create(CultureInfo.InvariantCulture, $"{odour.OdourId}: {plan.TotalSteps} steps in {result.Elapsed.TotalSeconds:0.0} s, {result.Run.Frames.Count} frames, spikes at hops {string.Join(", ", result.HopsWithSpikes)}");
        output.WriteLine(record);
        GateMeasurements.Record("EXPLORE calibrated-odour preset (mushroom body)", record);
    }

    private static string Mib(long? bytes) => bytes is null ? "n/a" : (bytes.Value / 1048576.0).ToString("0", CultureInfo.InvariantCulture);

    private static HttpClient Http() => new() { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress, Timeout = TimeSpan.FromMinutes(10) };
}
