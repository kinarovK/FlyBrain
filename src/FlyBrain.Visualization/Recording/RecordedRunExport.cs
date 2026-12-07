using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlyBrain.BrainClient;

namespace FlyBrain.Visualization.Recording;

/// <summary>
/// JSON export of a <see cref="RecordedRun"/> for teaching material and later analysis ("flybrain-recorded-run",
/// version 1): root ids (as strings, they exceed JavaScript's exact integers), roles, segment labels, the float32
/// baseline and every frame's absolute membrane (float32, base64 little-endian) with spike indices/counts, plus
/// provenance (dataset, domain, session, service, app, time, and any extra fields such as an exploration preset).
/// <see cref="Read"/> restores the run exactly.
/// </summary>
public static class RecordedRunExport
{
    public const string Format = "flybrain-recorded-run";
    public const int Version = 1;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static void Write(RecordedRun run, Stream stream, IReadOnlyDictionary<string, object?>? provenance = null, DateTimeOffset? exportedAt = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(stream);
        var file = new ExportFile
        {
            Format = Format,
            Version = Version,
            ExportedUtc = (exportedAt ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture),
            Provenance = BuildProvenance(run, provenance),
            Title = run.Title,
            Summary = run.Summary,
            SessionId = run.SessionId,
            Domain = run.Domain,
            RootIds = run.RootIds.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToList(),
            Roles = new ExportRoles
            {
                Input = Strings(run.Roles.InputRoots),
                Readout = Strings(run.Roles.ReadoutRoots),
                BuyPool = Strings(run.Roles.BuyPool),
                SellPool = Strings(run.Roles.SellPool),
            },
            PoolSpikeWeightMillivolts = run.PoolSpikeWeightMillivolts,
            BaselineMembraneF32Base64 = run.BaselineMembrane is null ? null : Float32Codec.EncodeBase64(run.BaselineMembrane),
            Segments = run.Segments.Select(s => new ExportSegment { Label = s.Label, FirstFrame = s.FirstFrame, FrameCount = s.FrameCount }).ToList(),
            Frames = run.Frames.Select(frame => new ExportFrame
            {
                Step = frame.Step,
                MembraneF32Base64 = frame.HasMembrane ? Float32Codec.EncodeBase64(frame.Membrane) : null,
                SpikeIndices = frame.SpikingIndices.ToList(),
                SpikeCounts = frame.SpikeCounts.Length > 0 ? frame.SpikeCounts.ToList() : null,
            }).ToList(),
        };
        JsonSerializer.Serialize(stream, file, Options);
    }

    public static RecordedRun Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var file = JsonSerializer.Deserialize<ExportFile>(stream, Options) ?? throw new FormatException("Empty run export.");
        if (file.Format != Format || file.Version != Version)
        {
            throw new FormatException($"Unsupported run export {file.Format} v{file.Version}.");
        }

        var roots = file.RootIds.Select(id => long.Parse(id, CultureInfo.InvariantCulture)).ToArray();
        var frames = file.Frames.Select(frame => new ActivityFrame(
            frame.Step,
            frame.MembraneF32Base64 is null ? [] : Float32Codec.DecodeBase64(frame.MembraneF32Base64, roots.Length),
            frame.SpikeIndices.ToArray(),
            frame.SpikeCounts?.ToArray())).ToArray();
        return new RecordedRun(
            file.Title,
            file.SessionId,
            file.Domain,
            roots,
            file.BaselineMembraneF32Base64 is null ? null : Float32Codec.DecodeBase64(file.BaselineMembraneF32Base64, roots.Length),
            frames,
            file.Segments.Select(s => new RecordedRunSegment(s.Label, s.FirstFrame, s.FrameCount)).ToArray(),
            new BrainRoleSets(Longs(file.Roles.Input), Longs(file.Roles.Readout), Longs(file.Roles.BuyPool), Longs(file.Roles.SellPool)),
            file.Summary,
            file.PoolSpikeWeightMillivolts);
    }

    /// <summary>Provenance block of an export file (for display and tests).</summary>
    public static JsonElement ReadProvenance(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("provenance").Clone();
    }

    /// <summary>A file name stem like <c>flybrain-20261207-153012-explore-strong-propagation-reference</c>.</summary>
    public static string FileStem(RecordedRun run, DateTimeOffset time)
    {
        var slug = new string(run.Title.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        while (slug.Contains("--", StringComparison.Ordinal))
        {
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        }

        slug = slug.Trim('-');
        return $"flybrain-{time.ToLocalTime():yyyyMMdd-HHmmss}-{(slug.Length > 60 ? slug[..60] : slug)}";
    }

    /// <summary>Default export folder: Documents\FlyBrain\exports.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FlyBrain", "exports");

    private static Dictionary<string, object?> BuildProvenance(RecordedRun run, IReadOnlyDictionary<string, object?>? extra)
    {
        var provenance = new Dictionary<string, object?>
        {
            ["dataset"] = "FlyWire FAFB v783",
            ["model"] = "FlyBrain LIF (brain-service v1); membrane in mV, step 0.1 ms",
            ["domain"] = run.Domain,
            ["session_id"] = run.SessionId,
            ["labels"] = run.Labels,
            ["frames"] = run.Frames.Count,
            ["recorded_roots"] = run.RootIds.Count,
            ["app"] = typeof(RecordedRunExport).Assembly.GetName().Version?.ToString(),
            ["note"] = "Model state of a simulation, not measured biological activity.",
        };
        foreach (var (key, value) in extra ?? new Dictionary<string, object?>())
        {
            provenance[key] = value;
        }

        return provenance;
    }

    private static List<string> Strings(IReadOnlyList<long> ids) => ids.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToList();

    private static long[] Longs(List<string> ids) => ids.Select(id => long.Parse(id, CultureInfo.InvariantCulture)).ToArray();

    private sealed class ExportFile
    {
        [JsonPropertyName("format")] public string Format { get; init; } = string.Empty;
        [JsonPropertyName("version")] public int Version { get; init; }
        [JsonPropertyName("exported_utc")] public string ExportedUtc { get; init; } = string.Empty;
        [JsonPropertyName("provenance")] public Dictionary<string, object?> Provenance { get; init; } = [];
        [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
        [JsonPropertyName("summary")] public string? Summary { get; init; }
        [JsonPropertyName("session_id")] public string SessionId { get; init; } = string.Empty;
        [JsonPropertyName("domain")] public string Domain { get; init; } = string.Empty;
        [JsonPropertyName("root_ids")] public List<string> RootIds { get; init; } = [];
        [JsonPropertyName("roles")] public ExportRoles Roles { get; init; } = new();
        [JsonPropertyName("pool_spike_weight_mV")] public double? PoolSpikeWeightMillivolts { get; init; }
        [JsonPropertyName("membrane_encoding")] public string MembraneEncoding { get; init; } = "float32-le-base64 absolute mV";
        [JsonPropertyName("baseline_membrane_f32_b64")] public string? BaselineMembraneF32Base64 { get; init; }
        [JsonPropertyName("segments")] public List<ExportSegment> Segments { get; init; } = [];
        [JsonPropertyName("frames")] public List<ExportFrame> Frames { get; init; } = [];
    }

    private sealed class ExportRoles
    {
        [JsonPropertyName("input")] public List<string> Input { get; init; } = [];
        [JsonPropertyName("readout")] public List<string> Readout { get; init; } = [];
        [JsonPropertyName("buy_pool")] public List<string> BuyPool { get; init; } = [];
        [JsonPropertyName("sell_pool")] public List<string> SellPool { get; init; } = [];
    }

    private sealed class ExportSegment
    {
        [JsonPropertyName("label")] public string Label { get; init; } = string.Empty;
        [JsonPropertyName("first_frame")] public int FirstFrame { get; init; }
        [JsonPropertyName("frame_count")] public int FrameCount { get; init; }
    }

    private sealed class ExportFrame
    {
        [JsonPropertyName("step")] public int Step { get; init; }
        [JsonPropertyName("membrane_f32_b64")] public string? MembraneF32Base64 { get; init; }
        [JsonPropertyName("spike_indices")] public List<int> SpikeIndices { get; init; } = [];
        [JsonPropertyName("spike_counts")] public List<int>? SpikeCounts { get; init; }
    }
}
