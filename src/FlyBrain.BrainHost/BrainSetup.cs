using System.Diagnostics;
using System.Text;
using FlyBrain.Common;

namespace FlyBrain.BrainHost;

/// <param name="HelpUrl">A web page or local file that explains how to fix the check (shown as a link).</param>
public sealed record SetupCheck(string Name, bool IsOk, string Detail, bool IsRequired = true, string? HelpUrl = null);

/// <summary>A Python interpreter found on PATH: how to start it and its version.</summary>
public sealed record SystemPython(string FileName, IReadOnlyList<string> Arguments, Version Version);

public interface IBrainSetup
{
    IReadOnlyList<SetupCheck> Check();

    /// <summary>Creates <c>.venv</c> and installs <c>brain/requirements.txt</c>.</summary>
    Task<bool> CreatePythonEnvironmentAsync(IProgress<string> log, CancellationToken cancellationToken = default);

    /// <summary>Downloads the compact FlyWire v783 data and builds the sparse graph (several GB, long).</summary>
    Task<bool> PrepareBrainDataAsync(IProgress<string> log, CancellationToken cancellationToken = default);
}

/// <summary>First-run checks and the one-click environment/data preparation.</summary>
public sealed class BrainSetup(BrainHostOptions options, Func<SystemPython?>? systemPythonProbe = null) : IBrainSetup
{
    public const string FlyWirePrinciplesUrl = "https://edit.flywire.ai/principles.html";

    public const string PythonDownloadUrl = "https://www.python.org/downloads/windows/";

    public const string MarketDataUrl = "https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/1h/";

    /// <summary>The documented minimum (README): Python 3.12.</summary>
    public static readonly Version MinimumPythonVersion = new(3, 12);

    private readonly Func<SystemPython?> _probeSystemPython = systemPythonProbe ?? ProbeSystemPython;

    public bool IsReleaseLayout => RepositoryLocator.IsReleaseLayout(options.RepositoryRoot);

    public string SparseGraphMetadataPath => Path.Combine(options.RepositoryRoot, "data", "flywire", "derived", "flytrader-sparse-v1", "metadata.json");

    public string PositionsMetadataPath => Path.Combine(options.RepositoryRoot, "data", "flywire", "derived", "positions-v1", "metadata.json");

    public string MarketDataDirectory => Path.Combine(options.RepositoryRoot, "data", "market", "binance");

    public IReadOnlyList<SetupCheck> Check()
    {
        var root = options.RepositoryRoot;
        var repositoryOk = File.Exists(options.ServerScriptPath);
        var dataOk = File.Exists(SparseGraphMetadataPath);
        var positionsOk = File.Exists(PositionsMetadataPath);
        var marketFiles = Directory.Exists(MarketDataDirectory)
            ? Directory.EnumerateFiles(MarketDataDirectory, "*.zip").Count()
            : 0;
        var marketReadme = Path.Combine(root, "data", "market", "README.md");
        var checks = new List<SetupCheck>();
        if (IsReleaseLayout)
        {
            checks.Add(new("FlyBrain release", repositoryOk, repositoryOk
                ? $"{RepositoryLocator.ReleaseVersion(root)} in {root}"
                : $"brain_service not found under {root} - unzip the whole release again."));
            var writable = IsWritable(root);
            checks.Add(new("Release folder writable", writable, writable
                ? "The Python environment (.venv) is created here."
                : $"Cannot write to {root}. Unzip FlyBrain into a folder you own (for example Documents), not Program Files."));
        }
        else
        {
            checks.Add(new("FlyBrain repository", repositoryOk, repositoryOk ? root : $"brain_service not found under {root}"));
        }

        checks.Add(CheckPython());
        var effectiveData = DataDirectory.Effective(root);
        checks.Add(new("Data folder", Directory.Exists(effectiveData),
            DataDirectory.LinkTarget(root) is { } linked ? $"{linked} (linked from {Path.Combine(root, "data")})" : effectiveData,
            IsRequired: false));
        checks.Add(new("FlyWire brain data", dataOk, dataOk ? "Sparse graph flytrader-sparse-v1 present." : "Missing - use 'Download brain data' (several GB)."));
        checks.Add(new("Brain positions", positionsOk, positionsOk ? "Neuron positions positions-v1 present." : "Optional: needed only by the 3D viewer - run scripts\\export_positions.py or 'Download brain data'.", IsRequired: false));
        checks.Add(new("Trader market data", marketFiles > 0, marketFiles > 0
                ? $"{marketFiles} kline files."
                : $"Optional, for Trader: download the 2024 BTCUSDT 1h monthly zips from data.binance.vision into {MarketDataDirectory} (see the README).",
            IsRequired: false, HelpUrl: marketFiles > 0 ? null : File.Exists(marketReadme) ? marketReadme : MarketDataUrl));
        return checks;
    }

    private SetupCheck CheckPython()
    {
        if (File.Exists(options.PythonExecutable))
        {
            return new("Python environment", true, options.PythonExecutable);
        }

        var system = _probeSystemPython();
        if (system is null)
        {
            return new("Python environment", false,
                $"Python {MinimumPythonVersion}+ is not installed. Install it from python.org (tick 'Add python.exe to PATH'), then click RE-CHECK.",
                HelpUrl: PythonDownloadUrl);
        }

        if (system.Version < MinimumPythonVersion)
        {
            return new("Python environment", false,
                $"Found Python {system.Version}; FlyBrain needs {MinimumPythonVersion}+. Install a newer Python from python.org, then click RE-CHECK.",
                HelpUrl: PythonDownloadUrl);
        }

        return new("Python environment", false, $"Missing .venv - use 'Create Python environment' (found Python {system.Version}).");
    }

    private static bool IsWritable(string directory)
    {
        var probe = Path.Combine(directory, $".write-test-{Environment.ProcessId}");
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async Task<bool> CreatePythonEnvironmentAsync(IProgress<string> log, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(options.PythonExecutable))
        {
            var basePython = await Task.Run(_probeSystemPython, cancellationToken);
            if (basePython is null || basePython.Version < MinimumPythonVersion)
            {
                log.Report(basePython is null
                    ? $"No Python found. Install Python {MinimumPythonVersion}+ from {PythonDownloadUrl} (tick 'Add python.exe to PATH'), then retry."
                    : $"Found Python {basePython.Version}, but FlyBrain needs {MinimumPythonVersion}+. Install it from {PythonDownloadUrl}, then retry.");
                return false;
            }

            log.Report($"Creating .venv with {basePython.FileName} {string.Join(' ', basePython.Arguments)} (Python {basePython.Version})...");
            var venvArguments = basePython.Arguments.Concat(new[] { "-m", "venv", ".venv" }).ToArray();
            if (await RunAsync(basePython.FileName, venvArguments, log, cancellationToken) != 0)
            {
                return false;
            }
        }

        log.Report("Installing brain requirements (numpy, scipy, pyarrow, fastapi, uvicorn, ...)...");
        return await RunAsync(options.PythonExecutable, new[] { "-m", "pip", "install", "-r", Path.Combine("brain", "requirements.txt") }, log, cancellationToken) == 0;
    }

    public async Task<bool> PrepareBrainDataAsync(IProgress<string> log, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(options.PythonExecutable))
        {
            log.Report("Create the Python environment first.");
            return false;
        }

        string[][] steps =
        [
            [Path.Combine("scripts", "download_connectome.py"), "--profile", "compact", "--agree-flywire-principles"],
            [Path.Combine("scripts", "preprocess_connectome.py")],
            [Path.Combine("scripts", "validate_connectome.py")],
            [Path.Combine("scripts", "preprocess_sparse_graph.py")],
            [Path.Combine("scripts", "validate_sparse_graph.py")],
            [Path.Combine("scripts", "export_positions.py"), "--replace"],
            [Path.Combine("scripts", "validate_positions.py")],
        ];
        foreach (var step in steps)
        {
            log.Report($"> python {string.Join(' ', step)}");
            if (await RunAsync(options.PythonExecutable, step, log, cancellationToken) != 0)
            {
                log.Report($"Step failed: {step[0]}. See the log above.");
                return false;
            }
        }

        return File.Exists(SparseGraphMetadataPath);
    }

    /// <summary>The first of <c>py -3</c>, <c>python</c>, <c>python3</c> that runs, with its version; null if none.</summary>
    public static SystemPython? ProbeSystemPython()
    {
        var candidates = OperatingSystem.IsWindows()
            ? new (string FileName, string[] Arguments)[] { ("py", new[] { "-3" }), ("python", Array.Empty<string>()), ("python3", Array.Empty<string>()) }
            : new (string FileName, string[] Arguments)[] { ("python3", Array.Empty<string>()), ("python", Array.Empty<string>()) };
        foreach (var (fileName, arguments) in candidates)
        {
            var version = TryGetVersion(fileName, arguments);
            if (version is not null)
            {
                return new SystemPython(fileName, arguments, version);
            }
        }

        return null;
    }

    /// <summary>Parses "Python 3.12.4" (the output of <c>python --version</c>).</summary>
    public static Version? ParsePythonVersion(string? output)
    {
        var match = System.Text.RegularExpressions.Regex.Match(output ?? string.Empty, @"Python\s+(\d+)\.(\d+)(?:\.(\d+))?");
        return match.Success
            ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0)
            : null;
    }

    private static Version? TryGetVersion(string fileName, string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments.Append("--version"))
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }

            // The Microsoft Store "python" alias exits non-zero without a version.
            return process.ExitCode == 0 ? ParsePythonVersion(output.Result + " " + error.Result) : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // not installed / not on PATH
        }
    }

    private async Task<int> RunAsync(string fileName, IReadOnlyList<string> arguments, IProgress<string> log, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = options.RepositoryRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["PYTHONUNBUFFERED"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) log.Report(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) log.Report(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        return process.ExitCode;
    }
}
