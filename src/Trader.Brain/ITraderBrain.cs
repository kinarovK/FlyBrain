using FlyBrain.Visualization.Recording;
using Trader.Core;

namespace Trader.Brain;

public interface ITraderBrain
{
    bool IsConnected { get; }

    int CacheSize { get; }

    TraderBrainLayout? Layout { get; }

    Task<TraderBrainStatus> ConnectAsync(IProgress<string>? log = null, CancellationToken cancellationToken = default);

    Task<BrainMarketEvaluation> EvaluateAsync(IReadOnlyList<MarketToken> tokens, CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="EvaluateAsync(IReadOnlyList{MarketToken}, CancellationToken)"/>, and also gives the recorder one
    /// segment per market token. Implementations without recording support ignore the recorder.
    /// </summary>
    Task<BrainMarketEvaluation> EvaluateAsync(IReadOnlyList<MarketToken> tokens, IActivityRecorder? recorder, CancellationToken cancellationToken = default) =>
        EvaluateAsync(tokens, cancellationToken);

    /// <summary>True when the answer for these tokens is cached (evaluating it again needs no brain call).</summary>
    bool IsCached(IReadOnlyList<MarketToken> tokens) => false;

    Task ReleaseAsync();
}
