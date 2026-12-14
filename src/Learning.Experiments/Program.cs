using System.Globalization;
using FlyBrain.BrainClient;
using FlyBrain.BrainHost;
using FlyBrain.Common;
using FlyBrain.Learning;
using FlyBrain.Learning.Conditioning;
using Learning.Experiments;

// Task 0011 L5 experiment runner. Usage:
//   dotnet run --project src/Learning.Experiments -- conditioning --protocol modules/learning/experiments/conditioning-v1/protocol.json
//     [--runs data/learning] [--seeds 1,2,3] [--conditions learning,zero_reward] [--smoke]
// Starts the brain service (or attaches to one already running at FLYBRAIN_BRAIN_SERVICE_URL / 127.0.0.1:8765), runs
// every seed and condition of the pre-registered protocol one session at a time, and writes the raw runs to
// <runs>/conditioning/<run-id>/. Completed runs are skipped and interrupted ones resume, so a rerun continues.
// Analysis: python scripts/analyze_conditioning.py.
//
// Task 0011 L6 (see TraderProgram):
//   dotnet run --project src/Learning.Experiments -- trader --protocol modules/learning/experiments/trader-v1/protocol.json [--instances 3]
//   dotnet run --project src/Learning.Experiments -- trader-protocol --protocol <new protocol.json>
if (args.Length > 0 && TraderCommand.Handles(args[0]))
{
    return await TraderProgram.RunAsync(args);
}

ConditioningCommand command;
try
{
    command = ConditioningCommand.Parse(args);
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine(ConditioningCommand.Usage);
    return 64;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
    Console.WriteLine("Cancellation requested; completed steps are checkpointed. Rerun the same command to resume.");
};

var root = RepositoryLocator.FindRoot();
var protocol = ConditioningProtocol.Load(Path.GetFullPath(command.ProtocolPath, root));
var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(root));
var options = LearningOptions.Load(LearningOptions.DefaultPath(root));
protocol.CheckInputs(calibration, options);
var store = new LearningRunStore(command.RunsRoot is null ? LearningRunStore.DefaultRoot(root) : Path.GetFullPath(command.RunsRoot, root));
var seeds = command.Smoke ? protocol.SmokeSeeds : protocol.Seeds;
if (command.Seeds is { } chosen)
{
    seeds = seeds.Where(s => chosen.Contains(s.Seed)).ToArray();
}

var conditions = command.Conditions ?? (command.Smoke ? protocol.SmokeConditions : protocol.ConditionOrder);
var baseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress;
await using var host = BrainProcessHost.Create(BrainHostOptions.CreateDefault(baseAddress));
host.LogReceived += (_, line) => { if (command.Verbose) Console.WriteLine($"[brain] {line}"); };
try
{
    Console.WriteLine($"Protocol {protocol.Id} sha256 {protocol.Sha256}");
    Console.WriteLine($"{seeds.Count} seeds x {conditions.Count} conditions -> {Path.Combine(store.Root, ConditioningProtocol.StoreModule)}");
    var status = await host.StartAsync(cancellation.Token);
    if (!status.IsReady)
    {
        Console.Error.WriteLine($"Brain service not ready: {status.Message}");
        return 2;
    }

    Console.WriteLine(status.OwnsProcess ? "Started the brain service." : "Attached to a running brain service.");
    using var http = new HttpClient { BaseAddress = baseAddress, Timeout = TimeSpan.FromMinutes(10) };
    var client = new BrainServiceClient(http);
    var started = DateTimeOffset.UtcNow;
    var progress = new ConsoleProgress(started);
    var infos = await new ConditioningExperiment(client, calibration, options, protocol, store).RunAsync(seeds, conditions, progress, cancellation.Token);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Done: {infos.Count} runs in {(DateTimeOffset.UtcNow - started).TotalMinutes:0.0} min."));
    Console.WriteLine("Analysis: .venv\\Scripts\\python.exe scripts\\analyze_conditioning.py");
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Cancelled. Rerun the same command to resume.");
    return 130;
}
catch (Exception exception) when (exception is BrainServiceException or LearningFingerprintMismatchException or InvalidOperationException or InvalidDataException or HttpRequestException)
{
    Console.Error.WriteLine($"Experiment stopped: {exception.Message}");
    return 1;
}
finally
{
    if (host.Status.OwnsProcess)
    {
        await host.StopAsync();
    }
}

namespace Learning.Experiments
{
    /// <summary>Command line of the runner.</summary>
    internal sealed record ConditioningCommand(string ProtocolPath, string? RunsRoot, IReadOnlySet<long>? Seeds, IReadOnlyList<ConditioningCondition>? Conditions, bool Smoke, bool Verbose)
    {
        public const string Usage =
            "Usage: Learning.Experiments conditioning --protocol <protocol.json> [--runs <dir, default data/learning>] [--seeds 1,2] [--conditions learning,zero_reward] [--smoke] [--verbose]";

        public static ConditioningCommand Parse(IReadOnlyList<string> args)
        {
            if (args.Count == 0 || args[0] != "conditioning")
            {
                throw new ArgumentException("The only command is 'conditioning'.");
            }

            string? protocol = null, runs = null;
            HashSet<long>? seeds = null;
            List<ConditioningCondition>? conditions = null;
            bool smoke = false, verbose = false;
            for (var i = 1; i < args.Count; i++)
            {
                string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
                switch (args[i])
                {
                    case "--protocol": protocol = Value(); break;
                    case "--runs": runs = Value(); break;
                    case "--seeds": seeds = Value().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => long.Parse(s, CultureInfo.InvariantCulture)).ToHashSet(); break;
                    case "--conditions":
                        try
                        {
                            conditions = Value().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(ConditioningConditions.Parse).ToList();
                        }
                        catch (FormatException exception)
                        {
                            throw new ArgumentException(exception.Message, exception);
                        }

                        break;
                    case "--smoke": smoke = true; break;
                    case "--verbose": verbose = true; break;
                    default: throw new ArgumentException($"Unknown option {args[i]}.");
                }
            }

            return new ConditioningCommand(protocol ?? throw new ArgumentException("--protocol is required."), runs, seeds, conditions, smoke, verbose);
        }
    }

    internal sealed class ConsoleProgress(DateTimeOffset started) : IProgress<string>
    {
        public void Report(string value) =>
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{(DateTimeOffset.UtcNow - started).TotalMinutes,5:0.0} min] {value}"));
    }
}
