using System.Buffers.Binary;

namespace FlyBrain.BrainClient;

/// <summary>Decodes the brain service's base64 little-endian float16 arrays.</summary>
public static class Float16Codec
{
    public const string Encoding = "float16-le-base64";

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
