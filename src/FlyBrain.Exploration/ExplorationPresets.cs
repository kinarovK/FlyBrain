using System.Text.Json;
using System.Text.Json.Serialization;
using FlyBrain.Common;

namespace FlyBrain.Exploration;

public static class ExplorationKinds
{
    public const string SingleRoot = "single_root";
    public const string TopoToken = "topo_token";
    public const string CellType = "cell_type";

    public static IReadOnlyList<string> All { get; } = [SingleRoot, TopoToken, CellType];
}

/// <summary>One stimulus preset of the EXPLORE sandbox (modules/explore/config/exploration-presets-v1.json).</summary>
public sealed record ExplorationPreset
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("kind")] public required string Kind { get; init; }
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("root_id")] public long? RootId { get; init; }
    [JsonPropertyName("token")] public string? Token { get; init; }
    [JsonPropertyName("cell_type")] public string? CellType { get; init; }
    [JsonPropertyName("amplitude")] public double Amplitude { get; init; }
    [JsonPropertyName("pulse_steps")] public int PulseSteps { get; init; }
    [JsonPropertyName("repetitions")] public int Repetitions { get; init; } = 1;
    [JsonPropertyName("gap_steps")] public int GapSteps { get; init; }
    [JsonPropertyName("settle_steps")] public int SettleSteps { get; init; }

    public int TotalSteps => (Repetitions * PulseSteps) + (Math.Max(0, Repetitions - 1) * GapSteps) + SettleSteps;
}

public sealed record ExplorationDefaults
{
    [JsonPropertyName("record_every_steps")] public int RecordEverySteps { get; init; } = 1;
    [JsonPropertyName("whole_record_every_steps")] public int WholeRecordEverySteps { get; init; } = 5;
    [JsonPropertyName("whole_top_changed")] public int WholeTopChanged { get; init; } = 20000;
    [JsonPropertyName("max_hops")] public int MaxHops { get; init; } = 6;
}

public sealed record ExplorationPresetFile
{
    public const string ExpectedFormat = "flybrain-exploration-presets";

    [JsonPropertyName("format")] public required string Format { get; init; }
    [JsonPropertyName("version")] public required int Version { get; init; }
    [JsonPropertyName("modelling_note")] public string ModellingNote { get; init; } = string.Empty;
    [JsonPropertyName("defaults")] public ExplorationDefaults Defaults { get; init; } = new();
    [JsonPropertyName("presets")] public required List<ExplorationPreset> Presets { get; init; }

    public static string DefaultPath(string repositoryRoot) =>
        Path.Combine(RepositoryLocator.ModuleDirectory(repositoryRoot, "explore"), "config", "exploration-presets-v1.json");

    public static ExplorationPresetFile LoadFromFile(string path) => Load(File.ReadAllText(path));

    /// <summary>Parses and checks the file's format, version and preset structure (not the service limits).</summary>
    public static ExplorationPresetFile Load(string json)
    {
        var file = JsonSerializer.Deserialize<ExplorationPresetFile>(json) ?? throw new InvalidOperationException("Empty exploration preset file.");
        if (file.Format != ExpectedFormat || file.Version != 1)
        {
            throw new InvalidOperationException($"Unsupported exploration preset format {file.Format} v{file.Version}.");
        }

        if (file.Presets.Count == 0 || file.Presets.Select(p => p.Id).Distinct().Count() != file.Presets.Count)
        {
            throw new InvalidOperationException("Exploration presets need unique ids.");
        }

        foreach (var preset in file.Presets)
        {
            var problems = ExplorationValidator.ValidateShape(preset);
            if (problems.Count > 0)
            {
                throw new InvalidOperationException($"Preset {preset.Id}: {string.Join("; ", problems)}");
            }
        }

        if (file.Defaults.RecordEverySteps < 1 || file.Defaults.WholeRecordEverySteps < 1 || file.Defaults.WholeTopChanged < 1 || file.Defaults.MaxHops is < 1 or > 16)
        {
            throw new InvalidOperationException("Invalid exploration defaults.");
        }

        return file;
    }
}
