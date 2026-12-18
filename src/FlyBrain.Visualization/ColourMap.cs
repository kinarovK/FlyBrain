namespace FlyBrain.Visualization;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Lerp(Rgb from, Rgb to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Rgb(Mix(from.R, to.R, t), Mix(from.G, to.G, t), Mix(from.B, to.B, t));
    }

    private static byte Mix(byte from, byte to, float t) => (byte)Math.Round(from + ((to - from) * t), MidpointRounding.AwayFromZero);
}

/// <summary>Colour of one root in one frame, plus whether it spiked (drawn as a flash).</summary>
public readonly record struct NeuronColour(Rgb Colour, bool Flash);

/// <summary>
/// Maps membrane change against the baseline (mV) to a diverging colour ramp:
/// <see cref="MinDeltaMv"/> → <see cref="Low"/>, 0 → <see cref="Neutral"/>, <see cref="MaxDeltaMv"/> → <see cref="High"/>.
/// Values outside the range are clamped; NaN is shown as neutral.
/// </summary>
public sealed class ColourMap
{
    public static readonly Rgb DefaultLow = new(40, 90, 220);
    public static readonly Rgb DefaultNeutral = new(90, 90, 100);
    public static readonly Rgb DefaultHigh = new(255, 200, 40);
    public static readonly Rgb DefaultFlash = new(255, 255, 255);

    public ColourMap(float minDeltaMv = -1f, float maxDeltaMv = 1f, Rgb? low = null, Rgb? neutral = null, Rgb? high = null, Rgb? flash = null)
    {
        if (!float.IsFinite(minDeltaMv) || !float.IsFinite(maxDeltaMv) || minDeltaMv >= 0f || maxDeltaMv <= 0f)
        {
            throw new ArgumentException("The colour range must be finite with min < 0 < max.");
        }

        MinDeltaMv = minDeltaMv;
        MaxDeltaMv = maxDeltaMv;
        Low = low ?? DefaultLow;
        Neutral = neutral ?? DefaultNeutral;
        High = high ?? DefaultHigh;
        FlashColour = flash ?? DefaultFlash;
    }

    public float MinDeltaMv { get; }

    public float MaxDeltaMv { get; }

    public Rgb Low { get; }

    public Rgb Neutral { get; }

    public Rgb High { get; }

    public Rgb FlashColour { get; }

    /// <summary>Membrane change scaled to [-1, 1] (clamped); 0 for NaN.</summary>
    public float Normalise(float deltaMv)
    {
        if (float.IsNaN(deltaMv))
        {
            return 0f;
        }

        return deltaMv >= 0f ? Math.Min(deltaMv / MaxDeltaMv, 1f) : -Math.Min(deltaMv / MinDeltaMv, 1f);
    }

    public Rgb MapDelta(float deltaMv)
    {
        var t = Normalise(deltaMv);
        return t >= 0f ? Rgb.Lerp(Neutral, High, t) : Rgb.Lerp(Neutral, Low, -t);
    }

    public Rgb Map(float membraneMv, float baselineMv) => MapDelta(membraneMv - baselineMv);

    /// <summary>Colours for every recorded root of a frame. Without membrane data all roots are neutral.</summary>
    public NeuronColour[] MapFrame(ActivityFrame frame, float[]? baselineMembrane)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var count = frame.HasMembrane ? frame.Membrane.Length : baselineMembrane?.Length ?? 0;
        if (frame.HasMembrane && baselineMembrane is not null && baselineMembrane.Length != count)
        {
            throw new ArgumentException("Baseline and frame sizes differ.", nameof(baselineMembrane));
        }

        var colours = new NeuronColour[count];
        for (var index = 0; index < count; index++)
        {
            var delta = frame.HasMembrane && baselineMembrane is not null ? frame.Membrane[index] - baselineMembrane[index] : 0f;
            colours[index] = new NeuronColour(MapDelta(delta), false);
        }

        foreach (var spiking in frame.SpikingIndices)
        {
            if (spiking < count)
            {
                colours[spiking] = colours[spiking] with { Flash = true };
            }
        }

        return colours;
    }
}
