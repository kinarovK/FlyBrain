using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FlyBrain.BrainClient;

namespace FlyBrain.Visualization.Viewer;

/// <summary>
/// JSON messages between C# and the viewer page (<c>Assets/BrainViewer</c>). Every message carries
/// <c>"v": <see cref="Version"/></c> and a <c>"type"</c>. Root ids are sent as strings because they exceed
/// the exact integer range of JavaScript numbers. Binary arrays are base64 little-endian.
/// The page never talks to the brain service; it only receives these messages.
/// </summary>
public static class ViewerProtocol
{
    public const int Version = 1;

    public static class Types
    {
        public const string SetLayout = "setLayout";
        public const string SetRoles = "setRoles";
        public const string PushFrames = "pushFrames";
        public const string SetSubset = "setSubset";
        public const string Seek = "seek";
        public const string Play = "play";
        public const string Pause = "pause";
        public const string Clear = "clear";
        public const string SetColourRange = "setColourRange";
        public const string Benchmark = "benchmark";
        public const string SetLearning = "setLearning";

        public const string Ready = "ready";
        public const string LayoutLoaded = "layoutLoaded";
        public const string FrameShown = "frameShown";
        public const string NeuronClicked = "neuronClicked";
        public const string Error = "error";
        public const string BenchmarkResult = "benchmarkResult";
    }

    /// <summary>Layout in /roots order: ids, positions in um (float32 x,y,z interleaved), placeholder flags and classes.</summary>
    public static string SetLayout(IReadOnlyList<NeuronLayoutEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var positions = new byte[entries.Count * 12];
        var hasPosition = new byte[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            BinaryPrimitives.WriteSingleLittleEndian(positions.AsSpan(index * 12, 4), entry.X);
            BinaryPrimitives.WriteSingleLittleEndian(positions.AsSpan((index * 12) + 4, 4), entry.Y);
            BinaryPrimitives.WriteSingleLittleEndian(positions.AsSpan((index * 12) + 8, 4), entry.Z);
            hasPosition[index] = entry.HasPosition ? (byte)1 : (byte)0;
        }

        return Write(Types.SetLayout, writer =>
        {
            writer.WriteNumber("count", entries.Count);
            writer.WriteString("unit", "um");
            WriteStrings(writer, "ids", entries.Select(entry => entry.RootId.ToString(CultureInfo.InvariantCulture)));
            writer.WriteString("positionsF32", Convert.ToBase64String(positions));
            writer.WriteString("hasPositionU8", Convert.ToBase64String(hasPosition));
            WriteStrings(writer, "cellTypes", entries.Select(entry => entry.CellType ?? string.Empty));
            WriteStrings(writer, "sides", entries.Select(entry => entry.Side ?? string.Empty));
            WriteStrings(writer, "superClasses", entries.Select(entry => entry.SuperClass ?? string.Empty));
        });
    }

    /// <summary>One role code per root, in layout order.</summary>
    public static string SetRoles(IReadOnlyList<ViewerRole> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return Write(Types.SetRoles, writer =>
        {
            writer.WriteStartArray("roles");
            foreach (var role in roles)
            {
                writer.WriteNumberValue((int)role);
            }

            writer.WriteEndArray();
        });
    }

    /// <summary>
    /// Frames as membrane change against <paramref name="baseline"/> (mV, float32) plus spike indices.
    /// Frame indices start at <paramref name="startIndex"/> and match <see cref="ActivityRecording"/> indices.
    /// </summary>
    /// <summary>
    /// Level of detail: the frames that follow cover only these layout indices (in frame-value order); every other
    /// root is drawn dimmed. Null clears the subset (frames cover every layout root). Also clears the frames.
    /// </summary>
    public static string SetSubset(IReadOnlyList<int>? layoutIndices) => Write(Types.SetSubset, writer =>
    {
        if (layoutIndices is null)
        {
            writer.WriteNumber("count", 0);
            writer.WriteNull("indicesI32");
            return;
        }

        var bytes = new byte[layoutIndices.Count * 4];
        for (var index = 0; index < layoutIndices.Count; index++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index * 4, 4), layoutIndices[index]);
        }

        writer.WriteNumber("count", layoutIndices.Count);
        writer.WriteString("indicesI32", Convert.ToBase64String(bytes));
    });

    /// <param name="pools">Optional BUY/SELL pool means per frame (pool overlay), same length as <paramref name="frames"/>.</param>
    public static string PushFrames(int startIndex, IReadOnlyList<ActivityFrame> frames, float[]? baseline, int rootCount, IReadOnlyList<PoolMeans>? pools = null)
    {
        if (pools is not null && pools.Count != frames.Count)
        {
            throw new ArgumentException("One pool entry per frame is required.", nameof(pools));
        }

        ArgumentNullException.ThrowIfNull(frames);
        ArgumentOutOfRangeException.ThrowIfNegative(startIndex);
        if (baseline is not null && baseline.Length != rootCount)
        {
            throw new ArgumentException("Baseline length differs from the root count.", nameof(baseline));
        }

        return Write(Types.PushFrames, writer =>
        {
            writer.WriteNumber("startIndex", startIndex);
            writer.WriteNumber("rootCount", rootCount);
            writer.WriteStartArray("frames");
            for (var offset = 0; offset < frames.Count; offset++)
            {
                var frame = frames[offset];
                var delta = new byte[rootCount * 4];
                if (frame.HasMembrane)
                {
                    if (frame.Membrane.Length != rootCount)
                    {
                        throw new ArgumentException($"Frame {frame.Step} has {frame.Membrane.Length} values for {rootCount} roots.", nameof(frames));
                    }

                    for (var index = 0; index < rootCount; index++)
                    {
                        var value = frame.Membrane[index] - (baseline?[index] ?? frame.Membrane[index]);
                        BinaryPrimitives.WriteSingleLittleEndian(delta.AsSpan(index * 4, 4), value);
                    }
                }

                writer.WriteStartObject();
                writer.WriteNumber("index", startIndex + offset);
                writer.WriteNumber("step", frame.Step);
                writer.WriteString("deltaF32", Convert.ToBase64String(delta));
                writer.WriteStartArray("spikes");
                foreach (var spike in frame.SpikingIndices)
                {
                    writer.WriteNumberValue(spike);
                }

                writer.WriteEndArray();
                if (pools is not null)
                {
                    writer.WriteStartArray("pool");
                    writer.WriteNumberValue(Math.Round(pools[offset].Buy, 6));
                    writer.WriteNumberValue(Math.Round(pools[offset].Sell, 6));
                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    /// <summary>
    /// LEARNING overlay (task 0011 L4), or null to remove it: title, approach/avoid/V, per-compartment w/w0 (mean, min,
    /// pairs below w0) and response, and the MBON tint (layout index, label code, strength 0..1). MBONs outside the
    /// layout are skipped.
    /// </summary>
    public static string SetLearning(LearningOverlay? overlay, IReadOnlyDictionary<long, int> layoutIndex)
    {
        ArgumentNullException.ThrowIfNull(layoutIndex);
        return Write(Types.SetLearning, writer =>
        {
            if (overlay is null)
            {
                writer.WriteNull("overlay");
                return;
            }

            var tint = overlay.Compartments
                .SelectMany(c => c.MbonRootIds.Where(layoutIndex.ContainsKey).Select(root => (Index: layoutIndex[root], Label: LearningOverlay.LabelCode(c.Label), Strength: (float)overlay.TintStrength(c))))
                .ToArray();
            var indices = new byte[tint.Length * 4];
            var strength = new byte[tint.Length * 4];
            for (var k = 0; k < tint.Length; k++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(indices.AsSpan(k * 4, 4), tint[k].Index);
                BinaryPrimitives.WriteSingleLittleEndian(strength.AsSpan(k * 4, 4), tint[k].Strength);
            }

            writer.WriteStartObject("overlay");
            writer.WriteString("title", overlay.Title);
            writer.WriteBoolean("plastic", overlay.Plastic);
            writer.WriteNumber("approach", Math.Round(overlay.Approach, 6));
            writer.WriteNumber("avoid", Math.Round(overlay.Avoid, 6));
            writer.WriteNumber("valence", Math.Round(overlay.Valence, 6));
            writer.WriteStartArray("compartments");
            foreach (var compartment in overlay.Compartments)
            {
                writer.WriteStartObject();
                writer.WriteString("name", compartment.Compartment);
                writer.WriteNumber("label", LearningOverlay.LabelCode(compartment.Label));
                writer.WriteNumber("mean", compartment.MeanRatio);
                writer.WriteNumber("min", compartment.MinRatio);
                writer.WriteNumber("below", compartment.PairsBelowW0);
                writer.WriteNumber("response", Math.Round(compartment.Response, 6));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartObject("tint");
            writer.WriteNumber("count", tint.Length);
            writer.WriteString("indicesI32", Convert.ToBase64String(indices));
            writer.WriteString("labelsU8", Convert.ToBase64String(tint.Select(t => t.Label).ToArray()));
            writer.WriteString("strengthF32", Convert.ToBase64String(strength));
            writer.WriteEndObject();
            writer.WriteEndObject();
        });
    }

    public static string Seek(int frameIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        return Write(Types.Seek, writer => writer.WriteNumber("index", frameIndex));
    }

    public static string Play(double framesPerSecond, bool loop)
    {
        if (!double.IsFinite(framesPerSecond) || framesPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        }

        return Write(Types.Play, writer =>
        {
            writer.WriteNumber("fps", framesPerSecond);
            writer.WriteBoolean("loop", loop);
        });
    }

    public static string Pause() => Write(Types.Pause, null);

    /// <summary>Removes all frames from the page; layout and roles stay.</summary>
    public static string Clear() => Write(Types.Clear, null);

    public static string SetColourRange(double minDeltaMv, double maxDeltaMv)
    {
        if (!double.IsFinite(minDeltaMv) || !double.IsFinite(maxDeltaMv) || minDeltaMv >= 0 || maxDeltaMv <= 0)
        {
            throw new ArgumentException("The colour range must be finite with min < 0 < max.");
        }

        return Write(Types.SetColourRange, writer =>
        {
            writer.WriteNumber("minDeltaMv", minDeltaMv);
            writer.WriteNumber("maxDeltaMv", maxDeltaMv);
        });
    }

    /// <summary>Asks the page to orbit the camera for <paramref name="milliseconds"/> and report the rendering speed.</summary>
    public static string Benchmark(int milliseconds = 3000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, 100);
        return Write(Types.Benchmark, writer => writer.WriteNumber("milliseconds", milliseconds));
    }

    /// <summary>Parses a message from the page. Returns null for malformed messages or another protocol version.</summary>
    public static ViewerPageMessage? ParsePageMessage(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != Version ||
                !root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var type = typeElement.GetString()!;
            int? index = root.TryGetProperty("index", out var indexElement) && indexElement.ValueKind == JsonValueKind.Number ? indexElement.GetInt32() : null;
            int? step = root.TryGetProperty("step", out var stepElement) && stepElement.ValueKind == JsonValueKind.Number ? stepElement.GetInt32() : null;
            int? count = root.TryGetProperty("count", out var countElement) && countElement.ValueKind == JsonValueKind.Number ? countElement.GetInt32() : null;
            long? rootId = root.TryGetProperty("rootId", out var rootElement) && rootElement.ValueKind == JsonValueKind.String &&
                long.TryParse(rootElement.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            string? message = root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String ? messageElement.GetString() : null;
            bool? webgl = root.TryGetProperty("webgl", out var webglElement) && webglElement.ValueKind is JsonValueKind.True or JsonValueKind.False ? webglElement.GetBoolean() : null;
            double? fps = root.TryGetProperty("fps", out var fpsElement) && fpsElement.ValueKind == JsonValueKind.Number ? fpsElement.GetDouble() : null;
            return new ViewerPageMessage(type, index, step, count, rootId, message, webgl, fps);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string Write(string type, Action<Utf8JsonWriter>? body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", Version);
            writer.WriteString("type", type);
            body?.Invoke(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteStrings(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }
}

/// <summary>A message from the viewer page.</summary>
public sealed record ViewerPageMessage(string Type, int? Index, int? Step, int? Count, long? RootId, string? Message, bool? WebGl, double? Fps = null);

/// <summary>Sends JSON messages to the viewer page (implemented by the WPF control).</summary>
public interface IBrainViewerBridge
{
    void Post(string json);
}
