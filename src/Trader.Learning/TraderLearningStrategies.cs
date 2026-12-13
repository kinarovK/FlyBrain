using System.Globalization;
using FlyBrain.Learning;
using Trader.Core;

namespace Trader.Learning;

/// <summary>
/// The learning Trader's action rule (learning spec section 7): BUY if V &gt; +delta, SELL if V &lt; -delta, otherwise
/// HOLD, with delta = deadZoneFraction x (|score(approach)| + |score(avoid)|).
/// </summary>
public static class TraderValenceRule
{
    public const double DefaultDeadZoneFraction = 0.10;

    public static double Delta(double approach, double avoid, double deadZoneFraction = DefaultDeadZoneFraction) =>
        deadZoneFraction * (Math.Abs(approach) + Math.Abs(avoid));

    public static TradeAction Decide(double approach, double avoid, double deadZoneFraction = DefaultDeadZoneFraction)
    {
        var valence = approach - avoid;
        var delta = Delta(approach, avoid, deadZoneFraction);
        return valence > delta ? TradeAction.Buy
            : valence < -delta ? TradeAction.Sell
            : TradeAction.Hold;
    }

    public static TradeAction Decide(ValenceResponse response, double deadZoneFraction = DefaultDeadZoneFraction)
    {
        ArgumentNullException.ThrowIfNull(response);
        return Decide(response.Approach, response.Avoid, deadZoneFraction);
    }
}

/// <summary>One state of a fly's frozen action table: the trial's group scores, V, delta and the action.</summary>
public sealed record TraderStateAction(int StateIndex, string OdourId, double Approach, double Avoid, double Valence, double Delta, TradeAction Action)
{
    public string Label => TraderLearningStates.Label(StateIndex);

    public static TraderStateAction From(int stateIndex, string odourId, double approach, double avoid, double deadZoneFraction = TraderValenceRule.DefaultDeadZoneFraction) =>
        new(stateIndex, odourId, approach, avoid, approach - avoid, TraderValenceRule.Delta(approach, avoid, deadZoneFraction),
            TraderValenceRule.Decide(approach, avoid, deadZoneFraction));
}

/// <summary>
/// A fly with frozen weights: every state was evaluated once (a reset before each trial, so the answer depends on the
/// state only) and the hour's action is looked up (learning spec 9.3, test-half caching).
/// </summary>
public sealed class StateTableStrategy : ITradingStrategy
{
    private readonly TradeAction[] _actions;

    public StateTableStrategy(string name, IReadOnlyList<TraderStateAction> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.Count != TraderLearningStates.Count || table.Select(s => s.StateIndex).Order().SequenceEqual(Enumerable.Range(0, TraderLearningStates.Count)) is false)
        {
            throw new ArgumentException("The table needs exactly one entry for each of the 15 states.", nameof(table));
        }

        Name = name;
        _actions = new TradeAction[TraderLearningStates.Count];
        foreach (var state in table)
        {
            _actions[state.StateIndex] = state.Action;
        }
    }

    public string Name { get; }

    public TradeAction ActionFor(int stateIndex) => _actions[stateIndex];

    public void Reset()
    {
    }

    public ValueTask<TradeDecision> DecideAsync(MarketSnapshot snapshot, bool hasPosition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var state = TraderLearningStates.StateIndex(snapshot.Tokens);
        return ValueTask.FromResult(new TradeDecision(_actions[state], TraderLearningStates.Label(state)));
    }
}

/// <summary>
/// Decisions logged during the train half (the plastic fly's online V of each hour, before that hour's reward), replayed
/// by candle index. A snapshot without a logged decision is refused.
/// </summary>
public sealed class LoggedDecisionStrategy(string name, IReadOnlyDictionary<int, TradeAction> actionsByCandleIndex) : ITradingStrategy
{
    public string Name { get; } = name;

    public void Reset()
    {
    }

    public ValueTask<TradeDecision> DecideAsync(MarketSnapshot snapshot, bool hasPosition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return actionsByCandleIndex.TryGetValue(snapshot.Index, out var action)
            ? ValueTask.FromResult(new TradeDecision(action))
            : throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"No logged decision for candle {snapshot.Index} ({snapshot.Candle.OpenTime:u})."));
    }
}

/// <summary>
/// The frozen Trader's decisions per token sequence (its brain resets before every evaluation, so the answer depends on
/// the tokens only), replayed without a brain session.
/// </summary>
public sealed class TokenTableStrategy(string name, IReadOnlyDictionary<string, TradeAction> actionsByTokens) : ITradingStrategy
{
    public string Name { get; } = name;

    public static string Key(IReadOnlyList<MarketToken> tokens) => MarketTokenText.Sequence(tokens);

    public void Reset()
    {
    }

    public ValueTask<TradeDecision> DecideAsync(MarketSnapshot snapshot, bool hasPosition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var key = Key(snapshot.Tokens);
        return actionsByTokens.TryGetValue(key, out var action)
            ? ValueTask.FromResult(new TradeDecision(action))
            : throw new InvalidOperationException($"No frozen-fly decision for the tokens {key}.");
    }
}

/// <summary>24 h momentum (learning spec 9.3): long if the 24 h return is &gt; 0 (BUY), out if it is &lt; 0 (SELL).</summary>
public sealed class Momentum24hStrategy : ITradingStrategy
{
    public string Name => "Momentum (24 h return)";

    public void Reset()
    {
    }

    public ValueTask<TradeDecision> DecideAsync(MarketSnapshot snapshot, bool hasPosition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var action = snapshot.TrendReturn > 0 ? TradeAction.Buy : snapshot.TrendReturn < 0 ? TradeAction.Sell : TradeAction.Hold;
        return ValueTask.FromResult(new TradeDecision(action));
    }
}
