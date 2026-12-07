using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyBrain.BrainClient;

/// <summary>Field names accepted by the recording request.</summary>
public static class BrainRecordFields
{
    public const string Membrane = "membrane";
    public const string Spikes = "spikes";
    public static readonly IReadOnlyList<string> All = [Membrane, Spikes];
}

/// <summary>Opt-in recording for <c>POST .../step</c>: one frame after every <see cref="EverySteps"/> steps.</summary>
public sealed class BrainRecordRequest
{
    [JsonPropertyName("every_steps")]
    public required int EverySteps { get; init; }

    [JsonPropertyName("roots")]
    public BrainRecordRoots Roots { get; init; } = BrainRecordRoots.Session;

    [JsonPropertyName("fields")]
    public IReadOnlyList<string> Fields { get; init; } = BrainRecordFields.All;
}

/// <summary>Either all session roots in <c>/roots</c> order (<c>"session"</c>) or an explicit root list.</summary>
[JsonConverter(typeof(BrainRecordRootsJsonConverter))]
public sealed class BrainRecordRoots
{
    public const string SessionValue = "session";

    private BrainRecordRoots(IReadOnlyList<long>? rootIds, int? topChanged = null)
    {
        RootIds = rootIds;
        TopChanged = topChanged;
    }

    public static BrainRecordRoots Session { get; } = new(null);

    /// <summary>The explicit root list, or null for <see cref="Session"/> and <see cref="TopChanged"/>.</summary>
    public IReadOnlyList<long>? RootIds { get; }

    /// <summary>Level of detail: record only the k most changed roots (sprint V4); null otherwise.</summary>
    public int? TopChanged { get; }

    public bool IsSession => RootIds is null && TopChanged is null;

    /// <summary>Record the <paramref name="k"/> roots that changed most over the request (spiked first, then largest |Δ membrane|).</summary>
    public static BrainRecordRoots TopChangedRoots(int k)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(k, 1);
        return new BrainRecordRoots(null, k);
    }

    public static BrainRecordRoots FromRootIds(IEnumerable<long> rootIds)
    {
        ArgumentNullException.ThrowIfNull(rootIds);
        var list = rootIds.ToArray();
        if (list.Length == 0)
        {
            throw new ArgumentException("At least one root id is required.", nameof(rootIds));
        }

        return new BrainRecordRoots(list);
    }
}

public sealed class BrainRecordRootsJsonConverter : JsonConverter<BrainRecordRoots>
{
    public override BrainRecordRoots Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            return document.RootElement.TryGetProperty("top_changed", out var k)
                ? BrainRecordRoots.TopChangedRoots(k.GetInt32())
                : throw new JsonException("Unknown root selection object.");
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString();
            return value == BrainRecordRoots.SessionValue
                ? BrainRecordRoots.Session
                : throw new JsonException($"Unknown root selection '{value}'.");
        }

        var rootIds = JsonSerializer.Deserialize<long[]>(ref reader, options)
            ?? throw new JsonException("Root selection must be \"session\" or a list of root ids.");
        return BrainRecordRoots.FromRootIds(rootIds);
    }

    public override void Write(Utf8JsonWriter writer, BrainRecordRoots value, JsonSerializerOptions options)
    {
        if (value.IsSession)
        {
            writer.WriteStringValue(BrainRecordRoots.SessionValue);
            return;
        }

        if (value.TopChanged is { } k)
        {
            writer.WriteStartObject();
            writer.WriteNumber("top_changed", k);
            writer.WriteEndObject();
            return;
        }

        writer.WriteStartArray();
        foreach (var rootId in value.RootIds!)
        {
            writer.WriteNumberValue(rootId);
        }

        writer.WriteEndArray();
    }
}

/// <summary>Recorded activity returned by a step request with <c>record</c>.</summary>
public sealed class BrainStepRecording
{
    [JsonPropertyName("every_steps")]
    public required int EverySteps { get; init; }

    [JsonPropertyName("root_ids_order")]
    public required BrainRecordRoots RootIdsOrder { get; init; }

    /// <summary>"session", "list" or "top_changed" (how the recorded roots were chosen).</summary>
    [JsonPropertyName("roots_selection")]
    public string RootsSelection { get; init; } = "session";

    [JsonPropertyName("recorded_root_count")]
    public required int RecordedRootCount { get; init; }

    [JsonPropertyName("fields")]
    public required List<string> Fields { get; init; }

    [JsonPropertyName("membrane_unit")]
    public required string MembraneUnit { get; init; }

    /// <summary>Encoding of frame membrane data: <see cref="BrainRecordingEncodings.MembraneDelta"/>.</summary>
    [JsonPropertyName("membrane_encoding")]
    public required string MembraneEncoding { get; init; }

    /// <summary>Encoding of the baseline: <see cref="BrainRecordingEncodings.Baseline"/>.</summary>
    [JsonPropertyName("membrane_baseline_encoding")]
    public required string MembraneBaselineEncoding { get; init; }

    [JsonPropertyName("baseline_step")]
    public required int BaselineStep { get; init; }

    /// <summary>Membrane (mV) before the first chunk, base64 little-endian float32; null when membrane was not recorded.</summary>
    [JsonPropertyName("baseline_membrane_f32_b64")]
    public string? BaselineMembraneF32Base64 { get; init; }

    [JsonPropertyName("frames")]
    public required List<BrainRecordingFrame> Frames { get; init; }
}

public sealed class BrainRecordingFrame
{
    /// <summary>Session simulation step after the chunk that produced the frame.</summary>
    [JsonPropertyName("step")]
    public required int Step { get; init; }

    /// <summary>Membrane minus the baseline (mV), base64 little-endian float16; null when membrane was not recorded.</summary>
    [JsonPropertyName("membrane_delta_f16_b64")]
    public string? MembraneDeltaF16Base64 { get; init; }

    /// <summary>Indices into the recorded roots that spiked since the previous frame.</summary>
    [JsonPropertyName("spike_indices")]
    public List<int>? SpikeIndices { get; init; }

    /// <summary>Spikes of each root in <see cref="SpikeIndices"/> during the chunk; present when every_steps &gt; 1.</summary>
    [JsonPropertyName("spike_counts")]
    public List<int>? SpikeCounts { get; init; }
}
