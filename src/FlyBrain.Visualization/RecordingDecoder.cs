using FlyBrain.BrainClient;

namespace FlyBrain.Visualization;

/// <summary>A decoded step recording: baseline plus frames, in the order of <see cref="RootIds"/>.</summary>
public sealed record DecodedRecording(IReadOnlyList<long> RootIds, int BaselineStep, float[]? BaselineMembrane, IReadOnlyList<ActivityFrame> Frames);

/// <summary>
/// Turns API recordings (<see cref="BrainStepRecording"/>) into validated <see cref="ActivityFrame"/>s with
/// absolute membrane values (float32 baseline + float16 delta).
/// </summary>
public static class RecordingDecoder
{
    /// <param name="sessionRootIds">
    /// Session roots in <c>GET .../roots</c> order; required to resolve <c>root_ids_order = "session"</c>.
    /// </param>
    public static DecodedRecording Decode(BrainStepRecording recording, IReadOnlyList<long>? sessionRootIds = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        if (recording.MembraneEncoding != BrainRecordingEncodings.MembraneDelta)
        {
            throw new FormatException($"Unsupported membrane encoding '{recording.MembraneEncoding}'.");
        }

        if (recording.MembraneBaselineEncoding != BrainRecordingEncodings.Baseline)
        {
            throw new FormatException($"Unsupported baseline encoding '{recording.MembraneBaselineEncoding}'.");
        }

        if (recording.MembraneUnit != "mV")
        {
            throw new FormatException($"Unsupported membrane unit '{recording.MembraneUnit}'.");
        }

        var rootIds = ResolveRoots(recording, sessionRootIds);
        var count = recording.RecordedRootCount;
        var hasMembrane = recording.Fields.Contains(BrainRecordFields.Membrane);
        var hasSpikes = recording.Fields.Contains(BrainRecordFields.Spikes);
        float[]? baseline = null;
        if (hasMembrane)
        {
            baseline = Float32Codec.DecodeBase64(
                recording.BaselineMembraneF32Base64 ?? throw new FormatException("Recording lacks the baseline membrane."), count);
        }

        var frames = new List<ActivityFrame>(recording.Frames.Count);
        var previousStep = recording.BaselineStep;
        foreach (var frame in recording.Frames)
        {
            if (frame.Step <= previousStep)
            {
                throw new FormatException($"Frame step {frame.Step} is not after step {previousStep}.");
            }

            previousStep = frame.Step;
            var membrane = hasMembrane
                ? BrainRecordingEncodings.ReconstructMembrane(baseline!, frame.MembraneDeltaF16Base64 ?? throw new FormatException($"Frame {frame.Step} lacks membrane data."))
                : [];
            int[] spikes = [];
            if (hasSpikes)
            {
                spikes = (frame.SpikeIndices ?? throw new FormatException($"Frame {frame.Step} lacks spike indices.")).ToArray();
                for (var index = 0; index < spikes.Length; index++)
                {
                    if (spikes[index] < 0 || spikes[index] >= count || (index > 0 && spikes[index] <= spikes[index - 1]))
                    {
                        throw new FormatException($"Frame {frame.Step} has invalid spike indices.");
                    }
                }
            }

            int[]? counts = null;
            if (hasSpikes && frame.SpikeCounts is { } spikeCounts)
            {
                counts = spikeCounts.ToArray();
                if (counts.Length != spikes.Length || counts.Any(count => count < 1))
                {
                    throw new FormatException($"Frame {frame.Step} has invalid spike counts.");
                }
            }

            frames.Add(new ActivityFrame(frame.Step, membrane, spikes, counts));
        }

        return new DecodedRecording(rootIds, recording.BaselineStep, baseline, frames);
    }

    /// <summary>Decodes and appends to <paramref name="target"/>; sets its baseline when it has none yet.</summary>
    public static void AppendTo(ActivityRecording target, BrainStepRecording recording, IReadOnlyList<long>? sessionRootIds = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var decoded = Decode(recording, sessionRootIds);
        if (!decoded.RootIds.SequenceEqual(target.RootIds))
        {
            throw new ArgumentException("Recording roots differ from the target recording roots.", nameof(recording));
        }

        if (target.BaselineMembrane is null && decoded.BaselineMembrane is not null)
        {
            target.SetBaseline(decoded.BaselineMembrane);
        }

        target.AppendRange(decoded.Frames);
    }

    private static IReadOnlyList<long> ResolveRoots(BrainStepRecording recording, IReadOnlyList<long>? sessionRootIds)
    {
        IReadOnlyList<long> rootIds;
        if (recording.RootIdsOrder.IsSession)
        {
            rootIds = sessionRootIds ?? throw new ArgumentException("A session-order recording needs the session root ids.", nameof(sessionRootIds));
        }
        else
        {
            rootIds = recording.RootIdsOrder.RootIds!;
        }

        if (rootIds.Count != recording.RecordedRootCount)
        {
            throw new FormatException($"Recording covers {recording.RecordedRootCount} roots but {rootIds.Count} root ids are known.");
        }

        return rootIds;
    }
}
