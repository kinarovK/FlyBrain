using System.Security.Cryptography;
using System.Text.Json;
using FlyBrain.Common;

namespace FlyBrain.Learning;

/// <summary>One calibrated odour channel of the L2 artifact: its PN roots are driven together with one amplitude.</summary>
public sealed record LearningOdour(string OdourId, int Rank, IReadOnlyList<string> Glomeruli, IReadOnlyList<long> PnRootIds, double AmplitudeMillivoltsPerMs, int KcActive);

/// <summary>One of the 15 Trader learning states (owner decision 14): one market hour is presented as this odour.</summary>
public sealed record TraderLearningState(int StateIndex, string ReturnToken, string TrendToken, string OdourId, int OdourRank);

/// <summary>
/// The L2 calibration artifact (<c>modules/learning/config/mb-calibration-v1.json</c>), read-only: the calibrated
/// odours with their amplitude (A), drive steps (D) and settle steps (S), the domain fingerprint it was measured on,
/// the KC-set overlaps and the 15-state Trader mapping. <see cref="Sha256"/> is the sha256 of the file bytes, the
/// same value the service reports as <c>calibration_fingerprint</c>.
/// </summary>
public sealed class LearningCalibration
{
    public const string FormatName = "flybrain-mb-calibration";
    public const int MinimumOdours = 15; // owner note 2026-12-11

    private readonly Dictionary<string, LearningOdour> _byId;
    private readonly double[][] _jaccard;

    private LearningCalibration(string path, string sha256, string domainFingerprint, int driveSteps, int settleSteps, double driveMs, double settleMs,
        IReadOnlyList<LearningOdour> odours, double[][] jaccard, IReadOnlyList<TraderLearningState> traderStates, IReadOnlyList<string> spareOdourIds)
    {
        Path = path;
        Sha256 = sha256;
        DomainFingerprint = domainFingerprint;
        DriveSteps = driveSteps;
        SettleSteps = settleSteps;
        DriveMilliseconds = driveMs;
        SettleMilliseconds = settleMs;
        Odours = odours;
        _byId = odours.ToDictionary(odour => odour.OdourId, StringComparer.Ordinal);
        _jaccard = jaccard;
        TraderStates = traderStates;
        SpareOdourIds = spareOdourIds;
    }

    public string Path { get; }

    /// <summary>sha256 (lower-case hex) of the artifact's bytes.</summary>
    public string Sha256 { get; }

    /// <summary>Fingerprint of the mushroom_body domain the calibration was measured on.</summary>
    public string DomainFingerprint { get; }

    public int DriveSteps { get; }

    public int SettleSteps { get; }

    public double DriveMilliseconds { get; }

    public double SettleMilliseconds { get; }

    /// <summary>The calibrated odours in rank order.</summary>
    public IReadOnlyList<LearningOdour> Odours { get; }

    /// <summary>The 15 Trader states, ordered by state index (3 x return index + trend index).</summary>
    public IReadOnlyList<TraderLearningState> TraderStates { get; }

    public IReadOnlyList<string> SpareOdourIds { get; }

    /// <summary>The repository's artifact path.</summary>
    public static string DefaultPath(string? repositoryRoot = null) =>
        System.IO.Path.Combine(repositoryRoot ?? RepositoryLocator.FindRoot(AppContext.BaseDirectory), "modules", "learning", "config", "mb-calibration-v1.json");

    /// <summary>The odour with this id ("odour-08") or rank as text ("5").</summary>
    public LearningOdour Odour(string idOrRank) =>
        _byId.TryGetValue(idOrRank, out var odour) ? odour
        : int.TryParse(idOrRank, out var rank) && Odours.FirstOrDefault(item => item.Rank == rank) is { } ranked ? ranked
        : throw new KeyNotFoundException($"Unknown calibrated odour '{idOrRank}'.");

    /// <summary>KC-set Jaccard overlap of two calibrated odours (artifact <c>overlap.jaccard</c>).</summary>
    public double Jaccard(string odourA, string odourB) => _jaccard[IndexOf(odourA)][IndexOf(odourB)];

    /// <summary>The pair of distinct odours with the lowest overlap (first in rank order on ties): A and B of a smoke run.</summary>
    public (LearningOdour A, LearningOdour B) LowestOverlapPair()
    {
        var best = (A: 0, B: 1, Value: double.PositiveInfinity);
        for (var a = 0; a < Odours.Count; a++)
        {
            for (var b = 0; b < Odours.Count; b++)
            {
                if (a != b && _jaccard[a][b] < best.Value)
                {
                    best = (a, b, _jaccard[a][b]);
                }
            }
        }

        return (Odours[best.A], Odours[best.B]);
    }

    /// <summary>The odour of a Trader state (return index 0-4, trend index 0-2; decision 14).</summary>
    public LearningOdour OdourForTraderState(int returnIndex, int trendIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(returnIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(returnIndex, 4);
        ArgumentOutOfRangeException.ThrowIfNegative(trendIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trendIndex, 2);
        return Odour(TraderStates[(3 * returnIndex) + trendIndex].OdourId);
    }

    public static LearningCalibration Load(string? path = null)
    {
        path ??= DefaultPath();
        var bytes = File.ReadAllBytes(path);
        try
        {
            return Parse(bytes, path);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new LearningCalibrationException($"The calibration artifact {path} is invalid: {exception.Message}", exception);
        }
    }

    internal static LearningCalibration Parse(byte[] bytes, string path)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.GetProperty("format").GetString() != FormatName || root.GetProperty("version").GetInt32() != 1)
        {
            throw new LearningCalibrationException($"{path} is not a {FormatName} v1 file.");
        }

        if (root.GetProperty("result").GetString() != "targets_met")
        {
            throw new LearningCalibrationException($"{path} did not meet its calibration targets; learning needs a passing calibration (learning spec 9.1).");
        }

        var selected = root.GetProperty("selected");
        var odours = root.GetProperty("odours").EnumerateArray().Select(item => new LearningOdour(
            item.GetProperty("odour_id").GetString()!,
            item.GetProperty("rank").GetInt32(),
            item.GetProperty("glomeruli").EnumerateArray().Select(g => g.GetString()!).ToArray(),
            item.GetProperty("pn_root_ids").EnumerateArray().Select(r => r.GetInt64()).ToArray(),
            item.GetProperty("amplitude_mV_per_ms").GetDouble(),
            item.GetProperty("kc_active").GetInt32())).OrderBy(odour => odour.Rank).ToArray();
        if (odours.Length < MinimumOdours || odours.Select(o => o.OdourId).Distinct().Count() != odours.Length || odours.Any(o => o.PnRootIds.Count == 0 || !(o.AmplitudeMillivoltsPerMs > 0)))
        {
            throw new LearningCalibrationException($"{path} needs at least {MinimumOdours} distinct odours with PN roots and a positive amplitude.");
        }

        var overlap = root.GetProperty("overlap");
        var order = overlap.GetProperty("odour_ids").EnumerateArray().Select(id => id.GetString()!).ToArray();
        var raw = overlap.GetProperty("jaccard").EnumerateArray().Select(row => row.EnumerateArray().Select(v => v.GetDouble()).ToArray()).ToArray();
        if (order.Length != odours.Length || raw.Length != order.Length || raw.Any(row => row.Length != order.Length))
        {
            throw new LearningCalibrationException($"{path}: the overlap matrix does not match the odour list.");
        }

        var position = order.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        var jaccard = odours.Select(a => odours.Select(b => raw[position[a.OdourId]][position[b.OdourId]]).ToArray()).ToArray();

        var trader = root.GetProperty("trader_learning_states");
        var states = trader.GetProperty("states").EnumerateArray().Select(item => new TraderLearningState(
            item.GetProperty("state_index").GetInt32(),
            item.GetProperty("return_token").GetString()!,
            item.GetProperty("trend_token").GetString()!,
            item.GetProperty("odour_id").GetString()!,
            item.GetProperty("odour_rank").GetInt32())).OrderBy(state => state.StateIndex).ToArray();
        var ids = odours.Select(o => o.OdourId).ToHashSet(StringComparer.Ordinal);
        if (!trader.GetProperty("available").GetBoolean() || states.Length != 15 || states.Select(s => s.StateIndex).SequenceEqual(Enumerable.Range(0, 15)) is false
            || states.Any(s => !ids.Contains(s.OdourId)) || states.Select(s => s.OdourId).Distinct().Count() != 15)
        {
            throw new LearningCalibrationException($"{path} needs the 15 Trader learning states, each on its own calibrated odour (owner decision 14).");
        }

        var spare = trader.TryGetProperty("spare_odour_ids", out var spareElement) ? spareElement.EnumerateArray().Select(s => s.GetString()!).ToArray() : [];
        return new LearningCalibration(
            path,
            Convert.ToHexStringLower(SHA256.HashData(bytes)),
            root.GetProperty("domain").GetProperty("fingerprint").GetString()!,
            selected.GetProperty("drive_steps").GetInt32(),
            selected.GetProperty("settle_steps").GetInt32(),
            selected.GetProperty("drive_ms").GetDouble(),
            selected.GetProperty("settle_ms").GetDouble(),
            odours,
            jaccard,
            states,
            spare);
    }

    private int IndexOf(string odourId)
    {
        var odour = Odour(odourId);
        for (var index = 0; index < Odours.Count; index++)
        {
            if (ReferenceEquals(Odours[index], odour))
            {
                return index;
            }
        }

        throw new KeyNotFoundException(odourId);
    }
}

public sealed class LearningCalibrationException(string message, Exception? inner = null) : Exception(message, inner);
