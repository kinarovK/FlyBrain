using System.Diagnostics;
using System.Globalization;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using FlyBrain.Visualization;
using FlyBrain.Visualization.Viewer;
using Xunit;
using Xunit.Abstractions;

namespace FlyBrain.Exploration.Tests;

/// <summary>
/// Sprint V4 real-brain checks (FLYBRAIN_REAL=1): the strong-propagation preset in the reference domain, a
/// whole-domain exploration with top_changed 20,000, and whole-brain viewer performance on real positions.
/// Timings and memory go to the gate report (GateMeasurements).
/// </summary>
public sealed class ExplorationRealBrainTests(ITestOutputHelper output)
{
    private const long MinimumAvailableBytesForWhole = 6L * 1024 * 1024 * 1024;
    private static readonly string Root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task StrongPropagation_InReference_SpikesBeyondHop0()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        using var http = Http();
        var client = new BrainServiceClient(http);
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("reference");
        var presets = ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(Root));
        var preset = presets.Presets.Single(p => p.Id == "strong-propagation");
        var plan = ExplorationPlan.Create(preset, "reference", session.ResolveStimulusRoots(preset), presets.Defaults);
        Assert.Empty(ExplorationValidator.Validate(plan, session.Limits));

        var result = await session.RunAsync(plan);

        Assert.Null(result.UnsafeStatus);
        Assert.Equal(912, result.Run.RootIds.Count);
        Assert.Equal(100, result.Run.Frames.Count);
        Assert.Contains(result.HopsWithSpikes, hop => hop > 0);

        // The same activity by the reference domain's own hop labels (distance from its 16 ORN_DA1 inputs).
        var hops = await client.GetHopsAsync(session.SessionId!, new BrainHopsRequest { SourceRootIds = plan.StimulusRoots, MaxHops = 6 });
        var byDomainHop = ExplorationSession.HopActivityOf(result.Run, session.Layout!.Select(e => e.RootId).ToArray(), hops.DomainHops()!, 6);
        var graph = Describe(result.Hops);
        var domain = Describe(byDomainHop);
        output.WriteLine($"graph distance: {graph}");
        output.WriteLine($"domain hops: {domain}");
        GateMeasurements.Record("Strong propagation (reference), spiking neurons per graph hop", graph);
        GateMeasurements.Record("Strong propagation (reference), spiking neurons per domain hop", domain);
        Assert.Contains(byDomainHop, h => h.Hop >= 2 && h.SpikingRoots > 0);
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task WholeDomainExploration_WithTopChanged20000_CompletesWithinTheServiceLimits()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (available < MinimumAvailableBytesForWhole)
        {
            var note = $"skipped: {available / (1 << 30)} GB available, the whole domain needs about {MinimumAvailableBytesForWhole / (1 << 30)} GB";
            output.WriteLine(note);
            GateMeasurements.Record("Whole-domain exploration", note);
            return;
        }

        using var http = Http();
        var client = new BrainServiceClient(http);
        var cacheDirectory = Path.Combine(Path.GetTempPath(), "flybrain-gate-layout-cache", Guid.NewGuid().ToString("N"));
        var cache = new LayoutDiskCache(cacheDirectory);
        await using var session = new ExplorationSession(client, cache, Root);
        try
        {
            var stopwatch = Stopwatch.StartNew();
            await session.EnsureSessionAsync("whole");
            var createAndLayout = stopwatch.Elapsed;
            var layoutMiss = cache.LastResult!;
            Assert.Equal(139_255, session.Layout!.Count);

            // A second load of the same layout comes from the disk cache.
            var hit = await cache.GetOrLoadAsync(client, session.SessionId!);
            Assert.Equal(LayoutCacheOutcome.Hit, cache.LastResult!.Outcome);
            Assert.Equal(139_255, hit.Count);

            var presets = ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(Root));
            var preset = presets.Presets.Single(p => p.Id == "strong-propagation");
            var plan = ExplorationPlan.Create(preset, "whole", session.ResolveStimulusRoots(preset), presets.Defaults);
            Assert.Equal(20_000, plan.TopChanged);
            Assert.Empty(ExplorationValidator.Validate(plan, session.Limits));

            var result = await session.RunAsync(plan);

            Assert.Null(result.UnsafeStatus);
            Assert.Equal(20_000, result.Run.RootIds.Count);
            Assert.Contains(result.HopsWithSpikes, hop => hop > 0);
            var managedMb = GC.GetTotalMemory(forceFullCollection: true) / 1048576.0;
            var record = string.Create(CultureInfo.InvariantCulture,
                $"session + whole domain + layout {createAndLayout.TotalSeconds:0.0} s (layout {layoutMiss.Outcome} {layoutMiss.Elapsed.TotalSeconds:0.0} s, cache hit {cache.LastResult.Elapsed.TotalSeconds:0.00} s); run {result.Elapsed.TotalSeconds:0.0} s for {plan.TotalSteps} steps (selection pass {result.SelectionPassElapsed?.TotalSeconds:0.0} s); {result.Run.Frames.Count} frames x 20,000 roots = {result.Run.EstimatedBytes / 1048576.0:0.0} MiB; test process managed heap {managedMb:0} MiB; spikes at hops {string.Join(", ", result.HopsWithSpikes)}");
            output.WriteLine(record);
            GateMeasurements.Record("Whole-domain strong propagation (top_changed 20,000)", record);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
            {
                Directory.Delete(cacheDirectory, recursive: true);
            }
        }
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task WholeBrainFrameBuildAndLevelOfDetailSelection_StayWithinBudget()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        using var http = Http();
        var client = new BrainServiceClient(http);
        await using var session = new ExplorationSession(client, LayoutDiskCache.CreateDefault(), Root);
        await session.EnsureSessionAsync("whole");
        var layout = session.Layout!;
        var roots = layout.Select(e => e.RootId).ToArray();
        Assert.Equal(139_255, roots.Length);
        await session.ReleaseAsync();

        // 20 synthetic frames over the real 139,255 roots (deterministic values; frame build does not depend on them).
        var random = new Random(4);
        var baseline = roots.Select(_ => -52f).ToArray();
        var recording = new ActivityRecording(roots, baseline, 20);
        for (var step = 1; step <= 20; step++)
        {
            recording.Append(new ActivityFrame(step, baseline.Select(v => v + (float)(random.NextDouble() * 0.5)).ToArray(), [step]));
        }

        var frames = recording.Frames().ToArray();
        ViewerProtocol.PushFrames(0, frames[..1], baseline, roots.Length); // warm-up
        var build = Stopwatch.StartNew();
        var json = ViewerProtocol.PushFrames(0, frames, baseline, roots.Length);
        build.Stop();
        var perFrameMs = build.Elapsed.TotalMilliseconds / frames.Length;

        var select = Stopwatch.StartNew();
        var topK = LevelOfDetail.SelectTopK(recording, 20_000);
        select.Stop();
        Assert.Equal(20_000, topK.Length);

        var layoutMessage = Stopwatch.StartNew();
        var layoutJson = ViewerProtocol.SetLayout(layout);
        layoutMessage.Stop();

        var record = string.Create(CultureInfo.InvariantCulture,
            $"pushFrames for 139,255 roots: {perFrameMs:0.0} ms per frame ({json.Length / 1e6 / frames.Length:0.00} MB JSON per frame); LOD top 20,000 of 139,255 over 20 frames: {select.Elapsed.TotalMilliseconds:0} ms; setLayout message for 139,255 roots: {layoutMessage.Elapsed.TotalMilliseconds:0} ms, {layoutJson.Length / 1e6:0.0} MB");
        output.WriteLine(record);
        GateMeasurements.Record("Whole-brain frame build and LOD selection", record);
        Assert.InRange(perFrameMs, 0, 150);                       // budget per full-brain frame
        Assert.InRange(select.Elapsed.TotalMilliseconds, 0, 3000); // budget for the selection

    }

    private static HttpClient Http() => new() { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress, Timeout = TimeSpan.FromMinutes(10) };

    private static string Describe(IEnumerable<HopActivity> hops) =>
        string.Join(", ", hops.Where(h => h.Hop >= 0).Select(h => string.Create(CultureInfo.InvariantCulture, $"hop {h.Hop}: {h.SpikingRoots}/{h.RecordedRoots}")));
}
