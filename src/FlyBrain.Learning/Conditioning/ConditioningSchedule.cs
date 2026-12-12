using System.Buffers.Binary;
using System.Security.Cryptography;
using FlyBrain.BrainClient;

namespace FlyBrain.Learning.Conditioning;

public enum ConditioningStepKind
{
    /// <summary>One trial of odour A or B, optionally followed by a reward call.</summary>
    Trial,

    /// <summary>Import the random weight perturbation (random-perturbation control only).</summary>
    Perturb,
}

/// <summary>One step of a conditioning run. <see cref="Reward"/> null means no reward call after the trial.</summary>
public sealed record ConditioningStep(int Index, ConditioningStepKind Kind, string Phase, char Role, string? OdourId, double? Reward)
{
    public const string PrePhase = "pre";
    public const string TrainingPhase = "training";
    public const string PostPhase = "post";

    public override string ToString() => Kind == ConditioningStepKind.Perturb
        ? "perturb weights"
        : $"{Phase} {Role} ({OdourId}){(Reward is { } r ? $", r = {r:+0;-0;0}" : string.Empty)}";
}

/// <summary>The step list of one seed and condition (protocol.json "phases" and "conditions").</summary>
public static class ConditioningSchedule
{
    public static IReadOnlyList<ConditioningStep> Build(ConditioningSeedPlan plan, ConditioningCondition condition)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var steps = new List<ConditioningStep>();
        void Add(ConditioningStepKind kind, string phase, char role, double? reward) =>
            steps.Add(new ConditioningStep(steps.Count, kind, phase, role, kind == ConditioningStepKind.Trial ? plan.Odour(role) : null, reward));

        Add(ConditioningStepKind.Trial, ConditioningStep.PrePhase, 'A', null);
        Add(ConditioningStepKind.Trial, ConditioningStep.PrePhase, 'B', null);
        if (condition == ConditioningCondition.RandomPerturbation)
        {
            Add(ConditioningStepKind.Perturb, ConditioningStep.TrainingPhase, '-', null);
        }
        else
        {
            var shuffled = plan.ShuffledRewardedTrials.ToHashSet();
            for (var i = 0; i < plan.TrainingOrder.Length; i++)
            {
                var role = plan.TrainingOrder[i];
                double? reward = condition switch
                {
                    ConditioningCondition.Learning => role == 'A' ? 1.0 : 0.0,
                    ConditioningCondition.ShuffledReward => shuffled.Contains(i) ? 1.0 : 0.0,
                    ConditioningCondition.ZeroReward => 0.0,
                    ConditioningCondition.PlasticityOff => null,
                    _ => throw new ArgumentOutOfRangeException(nameof(condition)),
                };
                Add(ConditioningStepKind.Trial, ConditioningStep.TrainingPhase, role, reward);
            }
        }

        Add(ConditioningStepKind.Trial, ConditioningStep.PostPhase, 'A', null);
        Add(ConditioningStepKind.Trial, ConditioningStep.PostPhase, 'B', null);
        return steps;
    }
}

/// <summary>The perturbed weights and how they match the learning run's total weight change.</summary>
public sealed record WeightPerturbation(float[] Weights, double TargetSumAbsDw, double RealizedSumAbsDw, int PairsDepressed, int LearningPairsDepressed)
{
    /// <summary>
    /// The random-perturbation control (protocol.json, condition random_perturbation): with SplitMix64(seed), every
    /// pair with w0 &gt; 0 in a Fisher-Yates order, and the learning run's per-pair depression fractions 1 - w/w0 (pairs
    /// with w &lt; w0) in a Fisher-Yates order from the same generator. Pair k of the order is depressed by
    /// fraction[k mod n] x w0 until the running sum of w0 - w reaches the learning run's sum; the last pair takes the
    /// remainder. The result stays within [0, w0] (float32).
    /// </summary>
    public static WeightPerturbation Build(ReadOnlySpan<float> w0, ReadOnlySpan<float> learned, long seed)
    {
        if (w0.Length != learned.Length || w0.Length == 0)
        {
            throw new ArgumentException("w0 and the learned weights must be non-empty and of equal length.");
        }

        var target = 0.0;
        var fractions = new List<double>();
        for (var i = 0; i < w0.Length; i++)
        {
            if (learned[i] > w0[i] || learned[i] < 0 || !float.IsFinite(learned[i]))
            {
                throw new ArgumentException($"Learned weight {i} is outside [0, w0].");
            }

            if (learned[i] < w0[i])
            {
                target += (double)w0[i] - learned[i];
                fractions.Add(1.0 - ((double)learned[i] / w0[i]));
            }
        }

        var weights = w0.ToArray();
        if (fractions.Count == 0)
        {
            return new WeightPerturbation(weights, 0, 0, 0, 0);
        }

        var rng = new SplitMix64(unchecked((ulong)seed));
        var positive = new List<int>(w0.Length);
        for (var i = 0; i < w0.Length; i++)
        {
            if (w0[i] > 0)
            {
                positive.Add(i);
            }
        }

        var pairs = positive.ToArray();
        rng.Shuffle(pairs);
        var order = fractions.ToArray();
        rng.Shuffle(order);
        var sum = 0.0;
        var depressed = 0;
        for (var k = 0; k < pairs.Length && sum < target; k++)
        {
            var j = pairs[k];
            var delta = Math.Min(order[k % order.Length] * w0[j], target - sum);
            weights[j] = Math.Max(0f, (float)(w0[j] - delta));
            sum += (double)w0[j] - weights[j];
        }

        // Count the pairs that actually changed. Near the end the remainder can round to no change in float32 and
        // the walk continues without changing anything (L5 official run, seeds 6 and 10); the weights are unaffected.
        for (var i = 0; i < w0.Length; i++)
        {
            if (weights[i] < w0[i])
            {
                depressed++;
            }
        }

        var realized = 0.0;
        for (var i = 0; i < w0.Length; i++)
        {
            realized += (double)w0[i] - weights[i];
        }

        return new WeightPerturbation(weights, target, realized, depressed, fractions.Count);
    }

    /// <summary>A copy of <paramref name="template"/> (fingerprints and counters) carrying <see cref="Weights"/>.</summary>
    public PlasticWeights ToPlasticWeights(PlasticWeights template)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (template.PairCount != Weights.Length)
        {
            throw new ArgumentException($"The template has {template.PairCount} pairs, the perturbation {Weights.Length}.");
        }

        var bytes = new byte[Weights.Length * 4];
        for (var i = 0; i < Weights.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), Weights[i]);
        }

        return new PlasticWeights
        {
            Format = template.Format, Version = template.Version, Rule = template.Rule, Parameters = template.Parameters,
            PlasticityConfigVersion = template.PlasticityConfigVersion, PlasticityConfigSha256 = template.PlasticityConfigSha256,
            DomainFingerprint = template.DomainFingerprint, CalibrationFingerprint = template.CalibrationFingerprint,
            PairCount = template.PairCount, PairsOrder = template.PairsOrder, W0Sha256 = template.W0Sha256,
            WeightsFloat32Base64 = Convert.ToBase64String(bytes), WeightsSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            RewardCount = template.RewardCount, TrialCount = template.TrialCount,
            Note = "L5 random weight perturbation control",
        };
    }
}

/// <summary>Pre/post values of one run and its discrimination index (learning spec 9.2).</summary>
public sealed record ConditioningOutcome(
    double PreA, double PostA, double PreB, double PostB,
    double PreApproachA, double PostApproachA, double PreAvoidA, double PostAvoidA,
    double PreApproachB, double PostApproachB, double PreAvoidB, double PostAvoidB)
{
    /// <summary>DI = [V_post(A) - V_pre(A)] - [V_post(B) - V_pre(B)].</summary>
    public double DiscriminationIndex => (PostA - PreA) - (PostB - PreB);

    /// <summary>DI / (|V_pre(A)| + |V_pre(B)| + 1e-9), reported only.</summary>
    public double NormalisedIndex => DiscriminationIndex / (Math.Abs(PreA) + Math.Abs(PreB) + 1e-9);

    /// <summary>The outcome from a run's trial records (phases "pre" and "post"); null while either test is missing.</summary>
    public static ConditioningOutcome? FromRecords(IEnumerable<LearningTrialRecord> records, string odourA, string odourB)
    {
        ArgumentNullException.ThrowIfNull(records);
        var list = records.ToList();
        LearningTrialRecord? Find(string phase, string odour) => list.LastOrDefault(r => r.Phase == phase && r.OdourId == odour);
        if (Find(ConditioningStep.PrePhase, odourA) is not { } preA || Find(ConditioningStep.PrePhase, odourB) is not { } preB
            || Find(ConditioningStep.PostPhase, odourA) is not { } postA || Find(ConditioningStep.PostPhase, odourB) is not { } postB)
        {
            return null;
        }

        return new ConditioningOutcome(preA.Valence, postA.Valence, preB.Valence, postB.Valence,
            preA.Approach, postA.Approach, preA.Avoid, postA.Avoid, preB.Approach, postB.Approach, preB.Avoid, postB.Avoid);
    }
}
