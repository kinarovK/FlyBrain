using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;

namespace FlyBrain.Visualization.Viewer;

/// <summary>Everything the viewer demo shows: layout, roles and the recorded Topo "North" token.</summary>
public sealed record ViewerDemoResult(
    string SessionId,
    IReadOnlyList<NeuronLayoutEntry> Layout,
    ViewerRole[] Roles,
    ActivityRecording Recording,
    long InputRoot,
    IReadOnlyList<long> ReadoutRoots);

/// <summary>
/// The viewer demo pipeline without any window: create a reference session, load its layout, reset,
/// stimulate the Topo North input root (1 step, amplitude from brain-channels.json) and let it settle
/// (22 steps), recording every step for all session roots. Roles: North = input, Topo's 128 readout
/// roots = readout. The caller owns the returned session and must delete it.
/// </summary>
public static class ViewerDemo
{
    public sealed record TopoChannelConfig(string ExecutionMode, string TransmitterMode, double Amplitude, int StimulusSteps, int SettleSteps, long NorthRoot);

    public static TopoChannelConfig LoadTopoChannels(string repositoryRoot)
    {
        var path = Path.Combine(RepositoryLocator.ModuleDirectory(repositoryRoot, "topo"), "config", "brain-channels.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        return new TopoChannelConfig(
            root.GetProperty("execution_mode").GetString()!,
            root.GetProperty("transmitter_mode").GetString()!,
            root.GetProperty("stimulus_amplitude").GetDouble(),
            root.GetProperty("stimulus_steps").GetInt32(),
            root.GetProperty("settle_steps").GetInt32(),
            root.GetProperty("channels").GetProperty("North")[0].GetInt64());
    }

    public static IReadOnlyList<long> LoadTopoReadoutRoots(string repositoryRoot)
    {
        var path = Path.Combine(RepositoryLocator.ModuleDirectory(repositoryRoot, "topo"), "config", "readout-population.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("root_ids").EnumerateArray().Select(value => value.GetInt64()).ToArray();
    }

    public static async Task<ViewerDemoResult> RunAsync(IBrainServiceClient client, string repositoryRoot, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var channels = LoadTopoChannels(repositoryRoot);
        var readout = LoadTopoReadoutRoots(repositoryRoot);
        progress?.Report("Creating a reference session...");
        var session = await client.CreateSessionAsync(
            new CreateBrainSessionRequest
            {
                ExecutionMode = Enum.Parse<BrainExecutionMode>(channels.ExecutionMode, ignoreCase: true),
                TransmitterMode = Enum.Parse<BrainTransmitterMode>(channels.TransmitterMode, ignoreCase: true),
            },
            cancellationToken);
        try
        {
            progress?.Report("Loading neuron positions...");
            var layout = await client.GetFullSessionLayoutAsync(session.SessionId, cancellationToken: cancellationToken);
            var rootIds = layout.Select(entry => entry.RootId).ToArray();
            var roles = ViewerRoles.Assign(rootIds, input: [channels.NorthRoot], readout: readout);

            progress?.Report("Recording the North token (1 stimulus step + 22 settle steps)...");
            await client.ResetSessionAsync(session.SessionId, cancellationToken);
            var recording = new ActivityRecording(rootIds);
            var record = new BrainRecordRequest { EverySteps = 1, Roots = BrainRecordRoots.Session };
            var requests = new[]
            {
                new BrainStepRequest { Steps = channels.StimulusSteps, Stimulus = [new BrainStimulus(channels.NorthRoot, channels.Amplitude)] },
                new BrainStepRequest { Steps = channels.SettleSteps },
            };
            foreach (var request in requests)
            {
                var (_, stepRecording) = await client.StepWithRecordingAsync(session.SessionId, request, record, cancellationToken);
                RecordingDecoder.AppendTo(recording, stepRecording, rootIds);
            }

            progress?.Report($"Recorded {recording.Count} frames for {rootIds.Length} neurons.");
            return new ViewerDemoResult(session.SessionId, layout, roles, recording, channels.NorthRoot, readout);
        }
        catch
        {
            try
            {
                await client.DeleteSessionAsync(session.SessionId, CancellationToken.None);
            }
            catch (Exception)
            {
                // The original failure is more useful than a failed cleanup.
            }

            throw;
        }
    }
}
