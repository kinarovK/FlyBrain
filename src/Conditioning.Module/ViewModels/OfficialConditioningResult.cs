using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Conditioning.Module.ViewModels;

/// <summary>One line of the official result table.</summary>
public sealed record OfficialConditionRow(string Condition, string MedianDi, string SeedsPositive, string RawP, string HolmP);

/// <summary>
/// The official L5 result (<c>modules/learning/experiments/conditioning-v1/summary.json</c>, written by
/// scripts/analyze_conditioning.py from the full pre-registered run). Read-only in the app.
/// </summary>
public sealed record OfficialConditioningResult(string Result, string ProtocolSha256, IReadOnlyList<OfficialConditionRow> Rows, IReadOnlyList<string> Criteria, string GroupChanges)
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["learning"] = "Learning", ["shuffled_reward"] = "Shuffled reward", ["zero_reward"] = "Zero reward",
        ["plasticity_off"] = "Plasticity off", ["random_perturbation"] = "Random perturbation",
    };

    public static string DefaultPath(string repositoryRoot) =>
        Path.Combine(repositoryRoot, "modules", "learning", "experiments", "conditioning-v1", "summary.json");

    /// <summary>The result at <paramref name="path"/>, or null when there is none yet.</summary>
    public static OfficialConditioningResult? TryLoad(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        var controls = root.GetProperty("statistics").GetProperty("controls");
        var rows = root.GetProperty("medians").EnumerateObject().Select(condition =>
        {
            var hasTest = controls.TryGetProperty(condition.Name, out var test);
            return new OfficialConditionRow(
                Names.GetValueOrDefault(condition.Name, condition.Name),
                condition.Value.GetProperty("di").GetDouble().ToString("+0.000;-0.000;0", CultureInfo.InvariantCulture),
                condition.Value.GetProperty("seeds_positive").GetInt32().ToString(CultureInfo.InvariantCulture),
                hasTest ? FormatP(test.GetProperty("p").GetDouble()) : "-",
                hasTest ? FormatP(test.GetProperty("p_holm").GetDouble()) : "-");
        }).ToArray();
        var criteria = root.GetProperty("criteria").EnumerateArray()
            .Select(c => $"{(c.GetProperty("passed").GetBoolean() ? "met" : "NOT met")}: {c.GetProperty("rule").GetString()}").ToArray();
        var learning = root.GetProperty("group_changes_median").GetProperty("learning");
        var groups = string.Create(CultureInfo.InvariantCulture,
            $"Learning, median post - pre: approach(A) {learning.GetProperty("d_approach_a").GetDouble():+0.00;-0.00}, avoid(A) {learning.GetProperty("d_avoid_a").GetDouble():+0.00;-0.00}, approach(B) {learning.GetProperty("d_approach_b").GetDouble():+0.00;-0.00}, avoid(B) {learning.GetProperty("d_avoid_b").GetDouble():+0.00;-0.00}");
        return new OfficialConditioningResult(root.GetProperty("result").GetString()!, root.GetProperty("protocol").GetProperty("sha256").GetString()!, rows, criteria, groups);
    }

    private static string FormatP(double p) => p >= 1e-3 ? p.ToString("0.000", CultureInfo.InvariantCulture) : p.ToString("0.0e0", CultureInfo.InvariantCulture);
}
