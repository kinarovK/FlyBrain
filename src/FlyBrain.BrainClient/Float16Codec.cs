using System.Buffers.Binary;

namespace FlyBrain.BrainClient;

/// <summary>Decodes the brain service's base64 little-endian float16 arrays.</summary>
public static class Float16Codec
{
    public static float[] DecodeBase64(string base64)
    {
        ArgumentNullException.ThrowIfNull(base64);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new FormatException("Membrane data is not valid base64.", exception);
        }

        if (bytes.Length % 2 != 0)
        {
            throw new FormatException($"float16 data must have an even byte length, got {bytes.Length}.");
        }

        var values = new float[bytes.Length / 2];
        for (var index = 0; index < values.Length; index++)
        {
            values[index] = (float)BinaryPrimitives.ReadHalfLittleEndian(bytes.AsSpan(index * 2, 2));
        }

        return values;
    }

    /// <summary>Decodes and checks the value count (number of recorded roots).</summary>
    public static float[] DecodeBase64(string base64, int expectedCount)
    {
        var values = DecodeBase64(base64);
        if (values.Length != expectedCount)
        {
            throw new FormatException($"Expected {expectedCount} float16 values, got {values.Length}.");
        }

        return values;
    }

    public static string EncodeBase64(ReadOnlySpan<float> values)
    {
        var bytes = new byte[values.Length * 2];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(index * 2, 2), (Half)values[index]);
        }

        return Convert.ToBase64String(bytes);
    }
}

/// <summary>Decodes the brain service's base64 little-endian float32 arrays (recording baselines).</summary>
public static class Float32Codec
{
    public static float[] DecodeBase64(string base64, int expectedCount)
    {
        ArgumentNullException.ThrowIfNull(base64);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new FormatException("Baseline data is not valid base64.", exception);
        }

        if (bytes.Length != expectedCount * 4)
        {
            throw new FormatException($"Expected {expectedCount} float32 values ({expectedCount * 4} bytes), got {bytes.Length} bytes.");
        }

        var values = new float[expectedCount];
        for (var index = 0; index < values.Length; index++)
        {
            values[index] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(index * 4, 4));
        }

        return values;
    }

    public static string EncodeBase64(ReadOnlySpan<float> values)
    {
        var bytes = new byte[values.Length * 4];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 4, 4), values[index]);
        }

        return Convert.ToBase64String(bytes);
    }
}

/// <summary>Recording encodings and the membrane reconstruction <c>baseline (float32) + delta (float16)</c>.</summary>
public static class BrainRecordingEncodings
{
    public const string MembraneDelta = "float16-delta-le-base64";
    public const string Baseline = "float32-le-base64";

    /// <summary>Absolute membrane (mV) of one frame from the decoded baseline and the frame's delta data.</summary>
    public static float[] ReconstructMembrane(float[] baseline, string deltaBase64)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var delta = Float16Codec.DecodeBase64(deltaBase64, baseline.Length);
        var membrane = new float[baseline.Length];
        for (var index = 0; index < membrane.Length; index++)
        {
            membrane[index] = (float)((double)baseline[index] + delta[index]);
        }

        return membrane;
    }
}
