using System.Globalization;
using System.Security.Cryptography;
using FlyBrain.BrainClient;
using FlyBrain.BrainHost;
using FlyBrain.Common;
using FlyBrain.Learning;
using Trader.Brain;
using Trader.Core;
using Trader.Learning;
using Trader.Market;

namespace Learning.Experiments;

/// <summary>Command line of the L6 commands.</summary>
internal sealed record TraderCommand(string Name, string ProtocolPath, string? RunsRoot, int? Instances, IReadOnlyList<string>? Jobs, bool Verbose)
{
    public const string ProtocolCommand = "trader-protocol";
    public const string RunCommand = "trader";

    public const string Usage =
        "Usage: Learning.Experiments trader --protocol <protocol.json> [--instances 3] [--runs <dir, default data/learning>] [--jobs learning,zero_reward,...] [--verbose]\n" +
        "       Learning.Experiments trader-protocol --protocol <protocol.json to write>";

    public static bool Handles(string command) => command is RunCommand or ProtocolCommand;

    public static TraderCommand Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !Handles(args[0]))
        {
            throw new ArgumentException("The trader commands are 'trader' and 'trader-protocol'.");
        }

        string? protocol = null, runs = null;
        int? instances = null;
        List<string>? jobs = null;
        var verbose = false;
        for (var i = 1; i < args.Count; i++)
        {
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--protocol": protocol = Value(); break;
                case "--runs" when args[0] == RunCommand: runs = Value(); break;
                case "--instances" when args[0] == RunCommand:
                    instances = int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 3
                        ? n : throw new ArgumentException("--instances takes 1-3 (decision 16: ports 8766-8768).");
                    break;
                case "--jobs" when args[0] == RunCommand: jobs = Value().Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(); break;
                case "--verbose": verbose = true; break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }

        return new TraderCommand(args[0], protocol ?? throw new ArgumentException("--protocol is required."), runs, instances, jobs, verbose);
    }

    /// <summary>The protocol's jobs whose run-id suffix or condition id is listed (all when none are).</summary>
    public IReadOnlyList<TraderJob> SelectJobs(TraderLearningProtocol protocol)
    {
        if (Jobs is null)
        {
            return protocol.Jobs;
        }

        var selected = protocol.Jobs.Where(job => Jobs.Contains(job.ConditionId) || Jobs.Contains(protocol.RunId(job)[(protocol.Id.Length + 1)..])).ToArray();
        return selected.Length > 0 ? selected : throw new ArgumentException($"--jobs matches no job of {protocol.Id}.");
    }
}

/// <summary>
/// Task 0011 L6. <c>trader-protocol</c> writes the pre-registered protocol from the repository inputs and the market
/// data. <c>trader</c> starts (or attaches to) brain-service instances on the protocol's ports (decision 16), runs every
/// fly job, one per instance at a time, resumably under data/learning/trader/, stops the instances it started, and
/// writes the backtests of all strategies to data/learning/trader/&lt;protocol&gt;-backtests/. Analysis:
/// scripts/analyze_trader_learning.py.
/// </summary>
internal static class TraderProgram
{
    public static async Task<int> RunAsync(string[] args)
    {
        TraderCommand command;
        try
        {
            command = TraderCommand.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine(TraderCommand.Usage);
            return 64;
        }

        var root = RepositoryLocator.FindRoot();
        var protocolPath = Path.GetFullPath(command.ProtocolPath, root);
        var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(root));
        var options = LearningOptions.Load(LearningOptions.DefaultPath(root));
        var marketDirectory = BinanceKlineLoader.DefaultDirectory(root);
        var market = new BinanceKlineLoader().LoadDirectory(marketDirectory);
        var extractor = new MarketFeatureExtractor();
        var snapshots = extractor.Extract(market.Candles);
        if (command.Name == TraderCommand.ProtocolCommand)
        {
            if (File.Exists(protocolPath))
            {
                Console.Error.WriteLine($"{protocolPath} exists; a pre-registered protocol is never overwritten.");
                return 1;
            }

            var (json, schedule) = BuildProtocol(root, calibration, options, marketDirectory, market, extractor, snapshots);
            Directory.CreateDirectory(Path.GetDirectoryName(protocolPath)!);
            await File.WriteAllTextAsync(protocolPath, json);
            Console.WriteLine($"Wrote {protocolPath}: {schedule.TrainTrials.Count} train trials ({schedule.RewardedTrials} rewarded), {schedule.TestSnapshots.Count} test hours.");
            return 0;
        }

        var protocol = TraderLearningProtocol.Load(protocolPath);
        try
        {
            protocol.CheckInputs(calibration, options);
            protocol.CheckMarketData(marketDirectory);
            var frozenPath = TraderBrainConfiguration.DefaultPath(root);
            if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(frozenPath))) != protocol.FrozenTraderConfigSha256)
            {
                throw new LearningFingerprintMismatchException($"{frozenPath} differs from the pre-registered protocol.", ["frozen_trader_config"]);
            }

            var schedule = TraderLearningSchedule.Build(market.Candles, snapshots, protocol.Split);
            protocol.CheckSchedule(schedule);
            var jobs = command.SelectJobs(protocol);
            var store = new LearningRunStore(command.RunsRoot is null ? LearningRunStore.DefaultRoot(root) : Path.GetFullPath(command.RunsRoot, root));
            var frozenConfiguration = TraderBrainConfiguration.LoadFromFile(frozenPath);
            var experiment = new TraderLearningExperiment(protocol, calibration, options, schedule, store, client => new TraderBrainSession(client, frozenConfiguration));
            var instances = command.Instances ?? protocol.Instances;
            return await RunWithInstancesAsync(command, protocol, instances, async (workers, progress, token) =>
            {
                Console.WriteLine($"Protocol {protocol.Id} sha256 {protocol.Sha256}");
                Console.WriteLine($"{jobs.Count} jobs on {workers.Count} instance(s) -> {Path.Combine(store.Root, TraderLearningProtocol.StoreModule)}");
                var infos = await experiment.RunAsync(workers, jobs, progress, token);
                if (jobs.Count == protocol.Jobs.Count)
                {
                    var flies = new List<TraderFlyRun>();
                    foreach (var (job, info) in protocol.Jobs.Zip(infos))
                    {
                        var records = job.Condition == TraderFlyCondition.FrozenFly
                            ? (IReadOnlyList<LearningTrialRecord>)[]
                            : (await store.ReadAsync(TraderLearningProtocol.StoreModule, info.RunId, token)).Trials;
                        flies.Add(new TraderFlyRun(job, info, records));
                    }

                    var (report, curves) = await TraderLearningEvaluation.RunAsync(protocol, calibration, market.Candles, schedule, flies, token);
                    var output = Path.Combine(store.Root, TraderLearningProtocol.StoreModule, protocol.Id + "-backtests");
                    await TraderLearningEvaluation.WriteAsync(output, report, curves, token);
                    Console.WriteLine($"Backtests: {output}");
                    Console.WriteLine("Analysis: .venv\\Scripts\\python.exe scripts\\analyze_trader_learning.py");
                }
            });
        }
        catch (Exception exception) when (exception is LearningFingerprintMismatchException or InvalidDataException or FileNotFoundException)
        {
            Console.Error.WriteLine($"Experiment stopped: {exception.Message}");
            return 1;
        }
    }

    /// <summary>The trader-v1 protocol.json bytes from the repository inputs and the market data (deterministic).</summary>
    internal static (string Json, TraderLearningSchedule Schedule) BuildProtocol(string root, LearningCalibration calibration, LearningOptions options, string marketDirectory,
        MarketDataSet market, MarketFeatureExtractor extractor, IReadOnlyList<MarketSnapshot> snapshots)
    {
        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        var plasticity = Path.Combine(root, "brain", "configs", "plasticity-v1.default.json");
        var frozen = TraderBrainConfiguration.DefaultPath(root);
        var readout = LearningOptions.DefaultPath(root);
        var files = Directory.EnumerateFiles(marketDirectory, $"{market.Symbol}-{market.Interval}-*.zip").Order(StringComparer.Ordinal)
            .Select(path => (Path.GetFileName(path), Sha(path))).ToArray();
        var schedule = TraderLearningSchedule.Build(market.Candles, snapshots, TraderLearningProtocolWriter.OfficialSplit);
        var json = TraderLearningProtocolWriter.Build("trader-v1", new TraderProtocolInputs(
            Relative(calibration.Path), calibration, Relative(readout), Sha(readout), Relative(plasticity), Sha(plasticity), Relative(frozen), Sha(frozen),
            Relative(marketDirectory), market.Symbol, market.Interval, files, extractor.Settings, schedule, options));
        return (json, schedule);
    }

    /// <summary>Starts the brain instances (or attaches), runs <paramref name="body"/>, and stops every instance it started.</summary>
    private static async Task<int> RunWithInstancesAsync(TraderCommand command, TraderLearningProtocol protocol, int instances,
        Func<IReadOnlyList<TraderWorker>, IProgress<string>, CancellationToken, Task> body)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
            Console.WriteLine("Cancellation requested; runs resume from their last checkpoint. Rerun the same command to continue.");
        };

        var hosts = new List<BrainProcessHost>();
        var clients = new List<HttpClient>();
        var started = DateTimeOffset.UtcNow;
        try
        {
            var workers = new List<TraderWorker>();
            foreach (var port in protocol.Ports.Take(instances))
            {
                var address = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}"));
                var host = BrainProcessHost.Create(BrainHostOptions.CreateDefault(address));
                host.LogReceived += (_, line) => { if (command.Verbose) Console.WriteLine($"[brain {port}] {line}"); };
                hosts.Add(host);
                var status = await host.StartAsync(cancellation.Token);
                if (!status.IsReady)
                {
                    Console.Error.WriteLine($"Brain service on port {port} not ready: {status.Message}");
                    return 2;
                }

                Console.WriteLine(status.OwnsProcess ? $"Started the brain service on port {port}." : $"Attached to a running brain service on port {port}.");
                var http = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromMinutes(10) };
                clients.Add(http);
                workers.Add(new TraderWorker(string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{port}"), new BrainServiceClient(http)));
            }

            await body(workers, new ConsoleProgress(started), cancellation.Token);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Done in {(DateTimeOffset.UtcNow - started).TotalMinutes:0.0} min."));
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
            foreach (var http in clients)
            {
                http.Dispose();
            }

            foreach (var host in hosts)
            {
                if (host.Status.OwnsProcess)
                {
                    await host.StopAsync();
                }

                await host.DisposeAsync();
            }
        }
    }
}
