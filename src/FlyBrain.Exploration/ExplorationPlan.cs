using System.Globalization;
using FlyBrain.BrainClient;

namespace FlyBrain.Exploration;

/// <summary>A labelled part of an exploration: one pulse, one gap or the settle period. Becomes one timeline segment.</summary>
public sealed record ExplorationBlock(string Label, int Steps, bool Stimulated);

/// <summary>One step request of an exploration (a block may need several because of the service limits).</summary>
public sealed record ExplorationRequest(int BlockIndex, int Steps, bool Stimulated);

/// <summary>
/// A preset resolved for one session domain: the stimulated roots, the pulse/gap/settle blocks and how they are
/// recorded (every step for all roots in "reference"; every k steps for the k most changed roots in "whole"; every
/// few steps for all roots in "mushroom_body").
/// </summary>
public sealed record ExplorationPlan(
    ExplorationPreset Preset,
    string Domain,
    IReadOnlyList<long> StimulusRoots,
    IReadOnlyList<ExplorationBlock> Blocks,
    int RecordEverySteps,
    int? TopChanged,
    int MaxHops)
{
    public int TotalSteps => Blocks.Sum(block => block.Steps);

    public bool IsLevelOfDetail => TopChanged is not null;

    public static ExplorationPlan Create(ExplorationPreset preset, string domain, IReadOnlyList<long> stimulusRoots, ExplorationDefaults defaults)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(stimulusRoots);
        ArgumentNullException.ThrowIfNull(defaults);
        var normalized = ExplorationDomains.Normalize(domain);
        var whole = normalized == ExplorationDomains.Whole;
        var blocks = new List<ExplorationBlock>();
        for (var repetition = 1; repetition <= preset.Repetitions; repetition++)
        {
            var suffix = preset.Repetitions > 1 ? $" {repetition.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
            blocks.Add(new ExplorationBlock($"pulse{suffix}", preset.PulseSteps, true));
            if (repetition < preset.Repetitions && preset.GapSteps > 0)
            {
                blocks.Add(new ExplorationBlock($"gap{suffix}", preset.GapSteps, false));
            }
        }

        if (preset.SettleSteps > 0)
        {
            blocks.Add(new ExplorationBlock("settle", preset.SettleSteps, false));
        }

        return new ExplorationPlan(
            preset,
            normalized,
            stimulusRoots.Distinct().ToArray(),
            blocks,
            normalized switch
            {
                ExplorationDomains.Whole => defaults.WholeRecordEverySteps,
                ExplorationDomains.MushroomBody => defaults.MushroomBodyRecordEverySteps,
                _ => defaults.RecordEverySteps,
            },
            whole ? defaults.WholeTopChanged : null,
            defaults.MaxHops);
    }

    /// <summary>The step requests: each block split so no request exceeds the step or frame limit.</summary>
    public IReadOnlyList<ExplorationRequest> Requests(BrainServiceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var maxSteps = Math.Max(1, Math.Min(limits.MaxStepsPerRequest, limits.MaxRecordFrames * RecordEverySteps));
        if (IsLevelOfDetail)
        {
            // Keep the whole-domain snapshot memory of one request under its limit as well.
            var bytesPerFrame = WholeDomainRoots * 6L;
            var framesBySnapshot = (int)Math.Max(1, (limits.MaxRecordSnapshotMegabytes * 1024L * 1024L) / bytesPerFrame);
            maxSteps = Math.Max(1, Math.Min(maxSteps, framesBySnapshot * RecordEverySteps));
        }

        var requests = new List<ExplorationRequest>();
        for (var index = 0; index < Blocks.Count; index++)
        {
            var remaining = Blocks[index].Steps;
            while (remaining > 0)
            {
                var steps = Math.Min(remaining, maxSteps);
                requests.Add(new ExplorationRequest(index, steps, Blocks[index].Stimulated));
                remaining -= steps;
            }
        }

        return requests;
    }

    /// <summary>Roots of the whole domain (FlyWire FAFB v783 canonical graph).</summary>
    public const int WholeDomainRoots = 139255;

    /// <summary>Roots of the mushroom_body domain (learning spec section 2.1; pinned by tests/golden/mushroom-body-domain-v1.json).</summary>
    public const int MushroomBodyDomainRoots = 5837;

    /// <summary>Roots recorded per frame in this plan's domain (an upper bound for the app-side memory check).</summary>
    public int RecordedRootsPerFrame => TopChanged ?? Domain switch
    {
        ExplorationDomains.Whole => WholeDomainRoots,
        ExplorationDomains.MushroomBody => MushroomBodyDomainRoots,
        _ => 1000,
    };
}

/// <summary>Checks presets and plans against the service limits before anything is sent.</summary>
public static class ExplorationValidator
{
    /// <summary>Sandbox guard (not a service limit): recorded frames x roots x 4 bytes kept in the app.</summary>
    public const long MaxRecordedBytes = 1L << 30;

    public static IReadOnlyList<string> ValidateShape(ExplorationPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var problems = new List<string>();
        if (!ExplorationKinds.All.Contains(preset.Kind))
        {
            problems.Add($"unknown kind '{preset.Kind}'");
        }

        if (preset.Kind == ExplorationKinds.SingleRoot && preset.RootId is null or <= 0)
        {
            problems.Add("a single-root preset needs root_id");
        }

        if (preset.Kind == ExplorationKinds.TopoToken && string.IsNullOrWhiteSpace(preset.Token))
        {
            problems.Add("a Topo-token preset needs token");
        }

        if (preset.Kind == ExplorationKinds.CellType && string.IsNullOrWhiteSpace(preset.CellType))
        {
            problems.Add("a cell-type preset needs cell_type");
        }

        if (preset.Kind == ExplorationKinds.GlomerulusChannel && string.IsNullOrWhiteSpace(preset.Glomerulus))
        {
            problems.Add("a glomerulus-channel preset needs glomerulus");
        }

        if (preset.Kind == ExplorationKinds.CalibratedOdour && string.IsNullOrWhiteSpace(preset.Odour))
        {
            problems.Add("a calibrated-odour preset needs odour (id or rank)");
        }

        if (!double.IsFinite(preset.Amplitude) || preset.Amplitude == 0)
        {
            problems.Add("amplitude must be a finite, non-zero number (mV/ms)");
        }

        if (preset.PulseSteps < 1 || preset.Repetitions < 1 || preset.GapSteps < 0 || preset.SettleSteps < 0)
        {
            problems.Add("pulse steps and repetitions must be at least 1, gap and settle steps at least 0");
        }

        return problems;
    }

    /// <summary>Problems that would make the service refuse a request (with the limit), or empty when the plan can run.</summary>
    public static IReadOnlyList<string> Validate(ExplorationPlan plan, BrainServiceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(limits);
        var problems = new List<string>(ValidateShape(plan.Preset));
        if (plan.StimulusRoots.Count == 0)
        {
            problems.Add("no stimulus roots were found in this domain");
        }

        if (plan.StimulusRoots.Count > limits.MaxStimulusEntries)
        {
            problems.Add($"{plan.StimulusRoots.Count} stimulus roots exceed max_stimulus_entries = {limits.MaxStimulusEntries}");
        }

        if (Math.Abs(plan.Preset.Amplitude) > limits.MaxAbsExternalCurrent)
        {
            problems.Add($"amplitude {plan.Preset.Amplitude.ToString(CultureInfo.InvariantCulture)} exceeds max_abs_external_current_mV_per_ms = {limits.MaxAbsExternalCurrent.ToString(CultureInfo.InvariantCulture)}");
        }

        if (plan.TopChanged is { } k && k > limits.MaxRecordRoots)
        {
            problems.Add($"top_changed {k} exceeds max_record_roots = {limits.MaxRecordRoots}");
        }

        if (plan.Preset.Kind == ExplorationKinds.GlomerulusChannel && plan.Domain != ExplorationDomains.MushroomBody)
        {
            problems.Add("glomerulus channels exist only in the mushroom_body domain");
        }

        if (plan.Preset.Kind == ExplorationKinds.CalibratedOdour && plan.Domain != ExplorationDomains.MushroomBody)
        {
            problems.Add("calibrated odours exist only in the mushroom_body domain");
        }

        if (plan.Domain == "whole" && limits.MaxWholeBrainSessions < 1)
        {
            problems.Add("the service allows no whole-brain session (max_whole_brain_sessions = 0)");
        }

        if (problems.Count == 0)
        {
            var requests = plan.Requests(limits);
            if (requests.Any(request => request.Steps > limits.MaxStepsPerRequest))
            {
                problems.Add($"a request exceeds max_steps_per_request = {limits.MaxStepsPerRequest}");
            }

            if (requests.Any(request => (request.Steps + plan.RecordEverySteps - 1) / plan.RecordEverySteps > limits.MaxRecordFrames))
            {
                problems.Add($"a request exceeds max_record_frames = {limits.MaxRecordFrames}");
            }

            var frames = requests.Sum(request => (long)((request.Steps + plan.RecordEverySteps - 1) / plan.RecordEverySteps));
            var roots = plan.RecordedRootsPerFrame;
            if (frames * roots * 4 > MaxRecordedBytes)
            {
                problems.Add($"the recording would keep {frames * roots * 4 / 1048576} MiB in the app (sandbox limit {MaxRecordedBytes / 1048576} MiB); use fewer steps or record less often");
            }
        }

        return problems;
    }
}
