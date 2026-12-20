using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyBrain.Common;

/// <summary>
/// Per-user app settings in <c>%LOCALAPPDATA%\FlyBrain\settings.json</c>. Shared by every unzipped release,
/// so a new version finds the same data folder.
/// </summary>
public sealed record FlyBrainSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>User-chosen data folder (null: the release folder's data/).</summary>
    [JsonPropertyName("dataDirectory")]
    public string? DataDirectory { get; init; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlyBrain", "settings.json");

    /// <summary>Reads the settings; a missing or unreadable file gives the defaults.</summary>
    public static FlyBrainSettings Load(string? path = null)
    {
        var file = path ?? DefaultPath;
        try
        {
            return File.Exists(file)
                ? JsonSerializer.Deserialize<FlyBrainSettings>(File.ReadAllText(file), JsonOptions) ?? new FlyBrainSettings()
                : new FlyBrainSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new FlyBrainSettings();
        }
    }

    public void Save(string? path = null)
    {
        var file = path ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(this, JsonOptions));
    }
}
