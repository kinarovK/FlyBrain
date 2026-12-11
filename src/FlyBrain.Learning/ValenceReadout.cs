using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;

namespace FlyBrain.Learning;

/// <summary>How mixed compartments (neither PAM nor PPL1 share >= 0.75) enter the approach/avoid groups.</summary>
public enum MixedCompartmentPolicy
{
    /// <summary>Left out of both groups (the learning spec section 7 table; default, owner decisions 6 and 15).</summary>
    Unused,

    /// <summary>Non-default option: avoid with the compartment's measured PAM share, approach with its measured PPL1 share.</summary>
    MeasuredShares,
}

/// <summary>Readout and recording settings of the learning client (<c>modules/learning/config/learning-client-v1.json</c>).</summary>
public sealed record LearningOptions
{
    public const string FormatName = "flybrain-learning-client";

    /// <summary>Weight of one spike in an MBON response (mV-equivalent), as in the Trader pool score.</summary>
    public double SpikeWeightMillivolts { get; init; } = 1.0;

    public MixedCompartmentPolicy MixedCompartments { get; init; } = MixedCompartmentPolicy.Unused;

    /// <summary>Frame interval when a trial is recorded for BRAIN VIEW.</summary>
    public int RecordEverySteps { get; init; } = 10;

    public static string DefaultPath(string? repositoryRoot = null) =>
        Path.Combine(repositoryRoot ?? RepositoryLocator.FindRoot(AppContext.BaseDirectory), "modules", "learning", "config", "learning-client-v1.json");

    public static LearningOptions Load(string? path = null)
    {
        path ??= DefaultPath();
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        if (root.GetProperty("format").GetString() != FormatName || root.GetProperty("version").GetInt32() != 1)
        {
            throw new InvalidOperationException($"{path} is not a {FormatName} v1 file.");
        }

        var readout = root.GetProperty("readout");
        var options = new LearningOptions
        {
            SpikeWeightMillivolts = readout.GetProperty("spike_weight_mV").GetProperty("value").GetDouble(),
            MixedCompartments = readout.GetProperty("mixed_compartments").GetProperty("value").GetString() switch
            {
                "measured_shares" => MixedCompartmentPolicy.MeasuredShares,
                "unused" => MixedCompartmentPolicy.Unused,
                var other => throw new InvalidOperationException($"{path}: unknown mixed_compartments value '{other}'."),
            },
            RecordEverySteps = root.GetProperty("recording").GetProperty("every_steps").GetProperty("value").GetInt32(),
        };
        if (!double.IsFinite(options.SpikeWeightMillivolts) || options.SpikeWeightMillivolts < 0 || options.RecordEverySteps < 1)
        {
            throw new InvalidOperationException($"{path}: spike_weight_mV must be >= 0 and every_steps >= 1.");
        }

        return options;
    }
}

/// <summary>One MBON of the readout: its compartment, label and group membership weights.</summary>
public sealed record ReadoutMbon(long RootId, string Compartment, string Label, double AvoidWeight, double ApproachWeight);

/// <summary>One compartment of the readout map.</summary>
public sealed record ReadoutCompartment(string Compartment, string Label, double SharePam, double SharePpl1, IReadOnlyList<long> MbonRootIds, double AvoidWeight, double ApproachWeight);

/// <summary>
/// The valence readout (learning spec section 7, owner decision 6, an application choice): MBONs of PAM compartments
/// form the "avoid" group, MBONs of PPL1 compartments the "approach" group; mixed compartments follow
/// <see cref="MixedCompartmentPolicy"/>. An MBON's response over a trial is its membrane change since the trial start
/// plus <c>spikeWeight</c> x its spikes; a group score is the membership-weighted mean of its MBONs' responses, and the
/// approach value is V = score(approach) - score(avoid). In this model a reward depresses the avoid group's response
/// to the paired odour, so V for that odour rises.
/// </summary>
public sealed class ValenceReadout
{
    public ValenceReadout(IReadOnlyList<MushroomBodyCompartment> compartments, LearningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(compartments);
        Options = options ?? new LearningOptions();
        var map = new List<ReadoutCompartment>();
        foreach (var compartment in compartments.OrderBy(c => c.Compartment, StringComparer.Ordinal))
        {
            if (compartment.MbonRootIds.Count == 0)
            {
                throw new InvalidOperationException($"Compartment {compartment.Compartment} lists no MBON roots; the brain service is older than task 0011 L4.");
            }

            var (avoid, approach) = compartment.Label switch
            {
                "PAM" => (1.0, 0.0),
                "PPL1" => (0.0, 1.0),
                _ when Options.MixedCompartments == MixedCompartmentPolicy.MeasuredShares => (compartment.SharePam, compartment.SharePpl1),
                _ => (0.0, 0.0),
            };
            map.Add(new ReadoutCompartment(compartment.Compartment, compartment.Label, compartment.SharePam, compartment.SharePpl1, compartment.MbonRootIds.ToArray(), avoid, approach));
        }

        Compartments = map;
        Mbons = map.SelectMany(c => c.MbonRootIds.Select(root => new ReadoutMbon(root, c.Compartment, c.Label, c.AvoidWeight, c.ApproachWeight))).ToArray();
        if (Mbons.Select(m => m.RootId).Distinct().Count() != Mbons.Count)
        {
            throw new InvalidOperationException("An MBON is listed in more than one compartment.");
        }

        MbonRootIds = Mbons.Select(m => m.RootId).ToArray();
    }

    public LearningOptions Options { get; }

    public IReadOnlyList<ReadoutCompartment> Compartments { get; }

    /// <summary>Every MBON of the readout, grouped by compartment (compartment name ascending).</summary>
    public IReadOnlyList<ReadoutMbon> Mbons { get; }

    /// <summary>The MBON roots in <see cref="Mbons"/> order: the one readout batch of a trial.</summary>
    public IReadOnlyList<long> MbonRootIds { get; }

    /// <summary>Approach/avoid scores, compartment responses and V from per-MBON spikes and membrane changes (in <see cref="Mbons"/> order).</summary>
    public ValenceResponse Evaluate(IReadOnlyList<int> spikes, IReadOnlyList<double> membraneDeltas)
    {
        ArgumentNullException.ThrowIfNull(spikes);
        ArgumentNullException.ThrowIfNull(membraneDeltas);
        if (spikes.Count != Mbons.Count || membraneDeltas.Count != Mbons.Count)
        {
            throw new ArgumentException($"One value per readout MBON ({Mbons.Count}) is required.");
        }

        var responses = new double[Mbons.Count];
        double avoidSum = 0, avoidWeight = 0, approachSum = 0, approachWeight = 0;
        int avoidSpikes = 0, approachSpikes = 0;
        for (var index = 0; index < Mbons.Count; index++)
        {
            var mbon = Mbons[index];
            responses[index] = membraneDeltas[index] + (Options.SpikeWeightMillivolts * spikes[index]);
            avoidSum += mbon.AvoidWeight * responses[index];
            avoidWeight += mbon.AvoidWeight;
            approachSum += mbon.ApproachWeight * responses[index];
            approachWeight += mbon.ApproachWeight;
            avoidSpikes += mbon.AvoidWeight > 0 ? spikes[index] : 0;
            approachSpikes += mbon.ApproachWeight > 0 ? spikes[index] : 0;
        }

        var compartments = new List<CompartmentResponse>(Compartments.Count);
        var offset = 0;
        foreach (var compartment in Compartments)
        {
            var count = compartment.MbonRootIds.Count;
            var spikeSum = 0;
            double deltaSum = 0, scoreSum = 0;
            for (var index = offset; index < offset + count; index++)
            {
                spikeSum += spikes[index];
                deltaSum += membraneDeltas[index];
                scoreSum += responses[index];
            }

            compartments.Add(new CompartmentResponse(compartment.Compartment, compartment.Label, count, spikeSum, deltaSum / count, scoreSum / count));
            offset += count;
        }

        var avoid = avoidWeight > 0 ? avoidSum / avoidWeight : 0;
        var approach = approachWeight > 0 ? approachSum / approachWeight : 0;
        return new ValenceResponse(approach, avoid, approach - avoid, approachSpikes, avoidSpikes, compartments, spikes.ToArray(), membraneDeltas.ToArray());
    }
}

/// <summary>An MBON compartment's response in one trial: spike total, mean membrane change and mean response (score units).</summary>
public sealed record CompartmentResponse(string Compartment, string Label, int MbonCount, int Spikes, double MeanMembraneDeltaMillivolts, double Score);

/// <summary>
/// The readout of one trial: group scores (mV-equivalent), the approach value V = approach - avoid, spike totals of the
/// MBONs counted in each group, per-compartment responses and the raw per-MBON values (in readout order).
/// </summary>
public sealed record ValenceResponse(
    double Approach,
    double Avoid,
    double Valence,
    int ApproachSpikes,
    int AvoidSpikes,
    IReadOnlyList<CompartmentResponse> Compartments,
    IReadOnlyList<int> MbonSpikes,
    IReadOnlyList<double> MbonMembraneDeltas);
