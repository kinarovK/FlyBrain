using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Learning;
using FlyBrain.Learning.Conditioning;

namespace FlyBrain.TestSupport;

/// <summary>
/// In-memory plastic mushroom_body brain for the learning client. Steps, resets, root pages and recordings are
/// answered by <see cref="FakeRecordingBrainClient"/>; on top it keeps a tiny plastic model: one weight per
/// (odour, compartment), 1.0 at w0. The odour driven in the last trial is "eligible"; a reward r scales its weights in
/// PAM-share compartments by (1 - 0.1 r) for r &gt; 0 and in PPL1-share compartments by (1 + 0.1 r) for r &lt; 0
/// (r = 0: nothing changes). A readout gives each MBON 10 x weight(last odour, its compartment) spikes (rounded) and a
/// membrane 0.5 mV above rest. Every call is logged.
/// </summary>
public sealed class FakeLearningBrainClient : IBrainServiceClient
{
    public const string Rule = "kc-mbon-three-factor-v1";

    // Compartments: name, label, PAM share, PPL1 share, MBON count.
    public static readonly (string Name, string Label, double Pam, double Ppl1, int Mbons)[] CompartmentTable =
    [
        ("MBON01", "PAM", 1.0, 0.0, 2),
        ("MBON11", "PPL1", 0.06, 0.94, 2),
        ("MBON22", "mixed", 0.38, 0.0, 1),
        ("MBON33", "mixed", 0.43, 0.57, 1),
    ];

    public const int OdourCount = 16;
    public const int PnPerOdour = 3;

    private readonly FakeRecordingBrainClient _inner;
    private readonly Dictionary<string, long[]> _mbons = [];
    private readonly double[,] _weights = new double[OdourCount, CompartmentTable.Length];
    private int? _eligibleOdour;
    private int? _lastOdour;
    private int _rewardCount;
    private int _trialCount;
    private bool _hasSteps;
    private readonly HashSet<string> _plasticSessions = [];

    public FakeLearningBrainClient()
    {
        var pnRoots = Enumerable.Range(0, OdourCount * PnPerOdour).Select(i => 720575940600000000L + i).ToArray();
        var mbonRoots = new List<long>();
        var next = 720575940700000000L;
        foreach (var compartment in CompartmentTable)
        {
            _mbons[compartment.Name] = Enumerable.Range(0, compartment.Mbons).Select(_ => next++).ToArray();
            mbonRoots.AddRange(_mbons[compartment.Name]);
        }

        PnRoots = pnRoots;
        _inner = new FakeRecordingBrainClient([.. pnRoots, .. mbonRoots, .. Enumerable.Range(0, 10).Select(i => 720575940800000000L + i)]);
        Calibration = LearningCalibration.Parse(Encoding.UTF8.GetBytes(CalibrationJson()), "fake-calibration.json");
        DomainFingerprint = Calibration.DomainFingerprint;
        CalibrationFingerprint = Calibration.Sha256;
        ResetWeights();
    }

    public LearningCalibration Calibration { get; }

    public IReadOnlyList<long> PnRoots { get; }

    public IReadOnlyList<long> AllMbons => CompartmentTable.SelectMany(c => _mbons[c.Name]).ToArray();

    public string DomainFingerprint { get; set; }

    public string? CalibrationFingerprint { get; set; }

    public string PlasticityConfigSha256 { get; set; } = new('c', 64);

    public int MaxStepsPerRequest { get; set; } = 1000;

    public bool CreatesFrozenSessions { get; set; }

    /// <summary>Round weights to float32 after every reward, like the engine (so export/import round trips are exact).</summary>
    public bool Float32Weights { get; set; }

    /// <summary>Delay of every step call (lets parallel workers interleave in tests).</summary>
    public TimeSpan StepDelay { get; set; }

    public string? SessionId { get; private set; }

    public List<string> Calls { get; } = [];

    public List<(string SessionId, bool ResetWeights)> Resets { get; } = [];

    public List<IReadOnlyList<long>> Readouts { get; } = [];

    public List<double> Rewards { get; } = [];

    public List<BrainStepRequest> StepRequests => _inner.StepRequests;

    public List<string> DeletedSessions { get; } = [];

    public CreateBrainSessionRequest? LastCreate { get; private set; }

    public int SessionsCreated { get; private set; }

    public double Weight(string odourId, string compartment) =>
        _weights[Calibration.Odour(odourId).Rank - 1, Array.FindIndex(CompartmentTable, c => c.Name == compartment)];

    public Task<BrainReadiness> GetReadinessAsync(CancellationToken cancellationToken = default) => _inner.GetReadinessAsync(cancellationToken);

    public Task<BrainInfo> GetBrainInfoAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("info");
        return Task.FromResult(new BrainInfo
        {
            ApiVersion = "v1",
            ServiceVersion = "fake",
            SourceBiology = new BrainSourceBiology { Dataset = "fake", CanonicalNeuronCount = 1, SourceEdgeRows = 1, RepresentedSynapses = 1, CsrPairCount = 1, GraphFormat = "fake" },
            ModelConfiguration = new BrainModelConfiguration { Model = "lif", DtMilliseconds = 0.1, WeightTransform = "fake", AvailableTransmitterModes = [], SupportedExecutionModes = [], ExternalStimulusNote = "" },
            ServiceLimits = BrainServiceLimits.Defaults with { MaxStepsPerRequest = MaxStepsPerRequest },
        });
    }

    public async Task<BrainSession> CreateSessionAsync(CreateBrainSessionRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add("create");
        LastCreate = request;
        SessionsCreated++;
        var session = await _inner.CreateSessionAsync(request, cancellationToken);
        SessionId = session.SessionId;
        var plastic = request.Plasticity == true && !CreatesFrozenSessions;
        if (plastic)
        {
            _plasticSessions.Add(session.SessionId);
        }

        _hasSteps = false;
        _eligibleOdour = null;
        _lastOdour = null;
        ResetWeights();
        return new BrainSession
        {
            ApiVersion = "v1", SessionId = session.SessionId, Status = "ready", ExecutionMode = request.ExecutionMode, NeuronCount = _inner.RootIds.Count,
            TransmitterMode = "transmitter", ResolvedConfiguration = session.ResolvedConfiguration, Plasticity = plastic,
        };
    }

    public Task<MushroomBodyOdours> GetMushroomBodyOdoursAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("odours");
        var odours = FakeRecordingBrainClient.OdoursOver(PnRoots, OdourCount, PnPerOdour, 40.0, Calibration.DriveSteps, Calibration.SettleSteps);
        return Task.FromResult(new MushroomBodyOdours
        {
            Domain = odours.Domain, RuleVersion = odours.RuleVersion, DomainFingerprint = DomainFingerprint, CalibrationArtifact = odours.CalibrationArtifact,
            DriveMs = odours.DriveMs, DriveSteps = odours.DriveSteps, SettleSteps = odours.SettleSteps, MeanJaccard = 0.05, MaxJaccard = 0.1, OdourCount = OdourCount, Odours = odours.Odours,
        });
    }

    /// <summary>True when the session was created plastic.</summary>
    public bool IsPlastic(string sessionId) => _plasticSessions.Contains(sessionId);

    private void RequirePlastic(string sessionId)
    {
        if (!_plasticSessions.Contains(sessionId))
        {
            throw BrainServiceException.Create(HttpStatusCode.Conflict, new BrainServiceError { Code = BrainServiceErrorCodes.PlasticityNotEnabled, Message = "frozen" });
        }
    }

    public Task<MushroomBodyDomainInfo> GetMushroomBodyDomainAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("domain");
        using var summary = JsonDocument.Parse("""{"neurons_by_group":{"MBON":6}}""");
        return Task.FromResult(new MushroomBodyDomainInfo
        {
            Domain = "mushroom_body", RuleVersion = "mushroom-body-domain-v1", RequiredTransmitterMode = "transmitter", Summary = summary.RootElement.Clone(),
            Compartments = CompartmentTable.Select(c => new MushroomBodyCompartment
            {
                Compartment = c.Name, MbonCount = c.Mbons, KcMbonSynapses = 100, DanMbonSynapses = 10, SharePam = c.Pam, SharePpl1 = c.Ppl1, SharePpl2 = 1 - c.Pam - c.Ppl1,
                Label = c.Label, MainDanTypes = [], MbonRootIds = [.. _mbons[c.Name]],
            }).ToList(),
            PreparationSeconds = 0, PreflightRequiredBytes = 0,
        });
    }

    public async Task<BrainStepResult> StepAsync(string sessionId, BrainStepRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add("step");
        if (StepDelay > TimeSpan.Zero)
        {
            await Task.Delay(StepDelay, cancellationToken);
        }

        var result = await _inner.StepAsync(sessionId, request, cancellationToken);
        _hasSteps = true;
        if (request.Stimulus is { Count: > 0 } stimulus)
        {
            var root = stimulus[0].RootId;
            var odour = Array.IndexOf(PnRoots.ToArray(), root) / PnPerOdour;
            _eligibleOdour = odour;
            _lastOdour = odour;
        }

        return result;
    }

    public Task<BrainSessionState> GetSessionStateAsync(string sessionId, CancellationToken cancellationToken = default) => _inner.GetSessionStateAsync(sessionId, cancellationToken);

    public Task<SessionRootsPage> GetSessionRootsAsync(string sessionId, int offset = 0, int limit = 64, CancellationToken cancellationToken = default) =>
        _inner.GetSessionRootsAsync(sessionId, offset, limit, cancellationToken);

    public Task<SessionLayoutPage> GetSessionLayoutAsync(string sessionId, int offset = 0, int limit = 1024, CancellationToken cancellationToken = default) =>
        _inner.GetSessionLayoutAsync(sessionId, offset, limit, cancellationToken);

    public Task<NeuronDiagnostic> GetNeuronDiagnosticAsync(string sessionId, long rootId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<BrainReadoutSnapshot> ReadoutAsync(string sessionId, IReadOnlyList<long> rootIds, CancellationToken cancellationToken = default)
    {
        Calls.Add("readout");
        Readouts.Add(rootIds.ToArray());
        var neurons = rootIds.Select(root =>
        {
            var compartment = Array.FindIndex(CompartmentTable, c => _mbons[c.Name].Contains(root));
            var spikes = _lastOdour is { } odour && compartment >= 0 ? (int)Math.Round(10 * _weights[odour, compartment]) : 0;
            var membrane = FakeRecordingBrainClient.RestMillivolts + (_lastOdour is null ? 0 : 0.5);
            return new BrainReadoutNeuron { RootId = root, MembraneMillivolts = membrane, RefractorySteps = 0, CumulativeSpikeCount = spikes, Note = "fake" };
        }).ToList();
        return Task.FromResult(new BrainReadoutSnapshot { SessionId = sessionId, SimulationStep = 0, SimulatedMilliseconds = 0, ReturnedCount = neurons.Count, Neurons = neurons });
    }

    public Task<BrainResetResult> ResetSessionAsync(string sessionId, CancellationToken cancellationToken = default) => ResetSessionAsync(sessionId, false, cancellationToken);

    public async Task<BrainResetResult> ResetSessionAsync(string sessionId, bool resetWeights, CancellationToken cancellationToken = default)
    {
        Calls.Add(resetWeights ? "reset+weights" : "reset");
        Resets.Add((sessionId, resetWeights));
        if (_hasSteps)
        {
            _trialCount++;
        }

        _hasSteps = false;
        _eligibleOdour = null;
        _lastOdour = null;
        if (resetWeights)
        {
            ResetWeights();
        }

        return await _inner.ResetSessionAsync(sessionId, cancellationToken);
    }

    public Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        Calls.Add("delete");
        DeletedSessions.Add(sessionId);
        return Task.CompletedTask;
    }

    public Task<BrainRewardResult> RewardAsync(string sessionId, BrainRewardRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add("reward");
        RequirePlastic(sessionId);
        Rewards.Add(request.Value);
        if (!double.IsFinite(request.Value) || request.Value is < -1 or > 1)
        {
            throw BrainServiceException.Create(HttpStatusCode.UnprocessableEntity, new BrainServiceError { Code = BrainServiceErrorCodes.InvalidReward, Message = "value" });
        }

        var changed = 0;
        var dopamine = new Dictionary<string, double>();
        for (var c = 0; c < CompartmentTable.Length; c++)
        {
            var level = (CompartmentTable[c].Label == "PAM" ? 1.0 : CompartmentTable[c].Label == "PPL1" ? 0.0 : CompartmentTable[c].Pam) * Math.Max(request.Value, 0)
                + (CompartmentTable[c].Label == "PPL1" ? 1.0 : CompartmentTable[c].Label == "PAM" ? 0.0 : CompartmentTable[c].Ppl1) * Math.Max(-request.Value, 0);
            dopamine[CompartmentTable[c].Name] = level;
            if (level > 0 && _eligibleOdour is { } odour)
            {
                var updated = Math.Max(0, _weights[odour, c] * (1 - (0.1 * level)));
                _weights[odour, c] = Float32Weights ? (float)updated : updated;
                changed++;
            }
        }

        _rewardCount++;
        var summary = Summary();
        return Task.FromResult(new BrainRewardResult
        {
            SessionId = sessionId, Value = request.Value, Dopamine = dopamine, PairsChanged = changed, SumAbsDw = 0, Weights = summary,
            WeightsSha256 = Sha(), RewardCount = _rewardCount, TrialCount = _trialCount, RewardWallSeconds = 0,
        });
    }

    public Task<PlasticWeights> ExportPlasticWeightsAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        Calls.Add("export");
        RequirePlastic(sessionId);
        var bytes = WeightBytes();
        return Task.FromResult(new PlasticWeights
        {
            Format = PlasticWeights.FormatName, Version = 1, Rule = Rule, Parameters = new() { ["tau_e_ms"] = 50.0, ["e_max"] = 5.0, ["eta"] = 0.05 },
            PlasticityConfigVersion = 1, PlasticityConfigSha256 = PlasticityConfigSha256, DomainFingerprint = DomainFingerprint, CalibrationFingerprint = CalibrationFingerprint,
            PairCount = _weights.Length, PairsOrder = "fake", W0Sha256 = new string('0', 64), WeightsFloat32Base64 = Convert.ToBase64String(bytes),
            WeightsSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), RewardCount = _rewardCount, TrialCount = _trialCount,
        });
    }

    public Task<PlasticWeightsImportResult> ImportPlasticWeightsAsync(string sessionId, PlasticWeights weights, CancellationToken cancellationToken = default)
    {
        Calls.Add("import");
        RequirePlastic(sessionId);
        var fields = new List<string>();
        if (weights.DomainFingerprint != DomainFingerprint) fields.Add("domain_fingerprint");
        if (weights.CalibrationFingerprint != CalibrationFingerprint) fields.Add("calibration_fingerprint");
        if (weights.PlasticityConfigSha256 != PlasticityConfigSha256) fields.Add("plasticity_config_sha256");
        if (fields.Count > 0)
        {
            var details = JsonDocument.Parse(JsonSerializer.Serialize(new { fields })).RootElement.Clone();
            throw BrainServiceException.Create(HttpStatusCode.Conflict, new BrainServiceError { Code = BrainServiceErrorCodes.WeightsFingerprintMismatch, Message = "mismatch", Details = details });
        }

        var values = weights.DecodeWeights();
        if (values.Length != _weights.Length || values.Any(v => !float.IsFinite(v) || v < 0 || v > 1))
        {
            throw BrainServiceException.Create(HttpStatusCode.UnprocessableEntity, new BrainServiceError { Code = BrainServiceErrorCodes.WeightsOutOfBounds, Message = "bounds" });
        }

        for (var index = 0; index < values.Length; index++)
        {
            _weights[index / CompartmentTable.Length, index % CompartmentTable.Length] = values[index];
        }

        _rewardCount = weights.RewardCount;
        _trialCount = weights.TrialCount;
        return Task.FromResult(new PlasticWeightsImportResult { SessionId = sessionId, Status = "imported", Weights = Summary(), WeightsSha256 = Sha(), RewardCount = _rewardCount, TrialCount = _trialCount });
    }

    public Task<PlasticWeightsImportResult> ResetPlasticWeightsAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        Calls.Add("reset-weights");
        ResetWeights();
        return Task.FromResult(new PlasticWeightsImportResult { SessionId = sessionId, Status = "weights_reset", Weights = Summary(), WeightsSha256 = Sha(), RewardCount = 0, TrialCount = 0 });
    }

    public Task<CompartmentWeights> GetCompartmentWeightsAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        Calls.Add("compartment-weights");
        return Task.FromResult(new CompartmentWeights
        {
            SessionId = sessionId, WeightsSha256 = Sha(), RewardCount = _rewardCount, TrialCount = _trialCount,
            Compartments = CompartmentTable.Select((c, index) =>
            {
                var column = Enumerable.Range(0, OdourCount).Select(o => _weights[o, index]).ToArray();
                return new CompartmentWeightSummary { Compartment = c.Name, SharePam = c.Pam, SharePpl1 = c.Ppl1, Pairs = OdourCount, MeanRatio = column.Average(), MinRatio = column.Min(), PairsBelowW0 = column.Count(w => w < 1) };
            }).ToList(),
        });
    }

    private void ResetWeights()
    {
        for (var o = 0; o < OdourCount; o++)
        {
            for (var c = 0; c < CompartmentTable.Length; c++)
            {
                _weights[o, c] = 1.0;
            }
        }

        _rewardCount = 0;
        _trialCount = 0;
    }

    private byte[] WeightBytes()
    {
        var bytes = new byte[_weights.Length * 4];
        var index = 0;
        foreach (var value in _weights)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index++ * 4, 4), (float)value);
        }

        return bytes;
    }

    private string Sha() => Convert.ToHexStringLower(SHA256.HashData(WeightBytes()));

    private PlasticWeightSummary Summary()
    {
        var all = _weights.Cast<double>().ToArray();
        return new PlasticWeightSummary { MinRatio = all.Min(), MeanRatio = all.Average(), MaxRatio = all.Max(), PairsBelowW0 = all.Count(w => w < 1) };
    }

    /// <summary>A calibration artifact over the fake's PN roots: 16 odours, 15 Trader states, drive 800 / settle 500 steps.</summary>
    public string CalibrationJson(string result = "targets_met", int odours = OdourCount, int states = 15, int driveSteps = 800, int settleSteps = 500)
    {
        var ids = Enumerable.Range(1, odours).Select(i => $"odour-{i:00}").ToArray();
        var odourList = ids.Select((id, i) => new
        {
            odour_id = id, rank = i + 1, glomeruli = new[] { "DA1", "VA2", "DL1", "DM2" }, pn_root_ids = PnRoots.Skip(i * PnPerOdour).Take(PnPerOdour).ToArray(),
            amplitude_mV_per_ms = 40.0, kc_active = 150 + i,
        });
        var jaccard = ids.Select((_, a) => ids.Select((_, b) => a == b ? 1.0 : (a + b == 3 ? 0.005 : 0.05 + (0.001 * (a + b)))).ToArray()).ToArray();
        string[] returns = ["ReturnStrongDown", "ReturnDown", "ReturnFlat", "ReturnUp", "ReturnStrongUp"];
        string[] trends = ["TrendDown", "TrendFlat", "TrendUp"];
        var stateList = Enumerable.Range(0, states).Select(s => new { state_index = s, return_token = returns[s / 3], trend_token = trends[s % 3], odour_id = ids[s], odour_rank = s + 1 });
        var artifact = new
        {
            format = "flybrain-mb-calibration", version = 1, result,
            domain = new { name = "mushroom_body", fingerprint = new string('d', 64) },
            selected = new { amplitude_mV_per_ms = 40.0, drive_ms = driveSteps / 10.0, drive_steps = driveSteps, settle_ms = settleSteps / 10.0, settle_steps = settleSteps },
            odours = odourList,
            overlap = new { odour_ids = ids, jaccard },
            trader_learning_states = new { available = true, states = stateList, spare_odour_ids = ids.Skip(15).ToArray() },
        };
        return JsonSerializer.Serialize(artifact);
    }

    /// <summary>A protocol over the fake calibration: two seeds of 3 + 3 training trials.</summary>
    public string ConditioningProtocolJson()
    {
        object Seed(long seed, string a, string b, string order, int[] shuffled) => new
        {
            seed, odour_a = a, odour_b = b, kc_jaccard = Calibration.Jaccard(a, b), training_order = order, shuffled_rewarded_trials = shuffled, perturbation_seed = seed * 31,
        };
        return JsonSerializer.Serialize(new
        {
            format = "flybrain-conditioning-protocol", version = 1, id = "conditioning-test",
            inputs = new
            {
                calibration = new { path = "fake", sha256 = Calibration.Sha256, domain_fingerprint = Calibration.DomainFingerprint },
                readout_config = new { path = "fake", sha256 = new string('0', 64) },
            },
            readout = new { mixed_compartments = "unused", spike_weight_mV = 1.0 },
            phases = new { training = new { trials = 6 } },
            condition_order = ConditioningConditions.All.Select(c => c.Id()),
            statistics = new { alpha = 0.01 },
            pass_criteria = new[] { new { id = "holm", rule = "r" } },
            seeds = new[] { Seed(1, "odour-01", "odour-04", "ABABBA", [0, 1, 2]), Seed(2, "odour-06", "odour-03", "BBAABA", [3, 4, 5]) },
            smoke_test = new { conditions = new[] { "learning", "zero_reward" }, training_trials = 2, seeds = new[] { Seed(1001, "odour-07", "odour-08", "AB", [1]) } },
        });
    }
}
