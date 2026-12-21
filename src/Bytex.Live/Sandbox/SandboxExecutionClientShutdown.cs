using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;

namespace Bytex.Live.Sandbox;

public sealed partial class SandboxExecutionClient
{
    private readonly Dictionary<MarketKey, (string Source, long Revision)> _cleanupTouches = new();
    private readonly Dictionary<MarketKey, Bar> _cleanupBars = new();
    private readonly Dictionary<MarketKey, long> _recoveryBarTimes = new();
    private Order? _recoveryReduction;

    internal (string Source, long Revision)? CleanupLiquidityVersion(MarketKey id)
    {
        if (_config.MatchAgainstBook && CurrentBook(id) is { UpdateCount: > 0 } book &&
            (book.BestBidPrice is not null || book.BestAskPrice is not null))
        {
            return ("book", book.UpdateCount);
        }
        if (!RecoveryCloseOnly && _cleanupTouches.TryGetValue(id, out var touch)) { return touch; }
        if (CurrentQuote(id) is { } quote) { return ("quote", quote.EventTime.Value); }
        return _cleanupBars.TryGetValue(id, out var bar) ? ("bar", bar.EventTime.Value) : null;
    }

    // Recovery must not match retained orders. Only a scoped reduction, after cancellation,
    // can consume fresh provider candles. Replaying a candle would replenish its volume.
    private void ApplyRecoveryBar(MarketKey id)
    {
        if (!_cleanupBars.TryGetValue(id, out var bar) || CurrentQuote(id) is not null ||
            _config.MatchAgainstBook && CurrentBook(id) is { UpdateCount: > 0 } ||
            _recoveryBarTimes.TryGetValue(id, out var previous) && bar.EventTime.Value <= previous)
        {
            return;
        }
        _recoveryBarTimes[id] = bar.EventTime.Value;
        _exchange.ProcessBar(bar);
    }

    internal MarketOrder CloseSandboxPosition(TradingRuntime runtime, Position position)
    {
        if (!IsConnected || !_durableReady || !position.IsOpen || position.AccountId != AccountId ||
            position.MarketKey.Venue != Venue || !ReferenceEquals(runtime.Cache, Services.Cache) ||
            !ReferenceEquals(runtime.Cache.Position(position.Id), position) ||
            runtime.OrderPolicy.TradingState != TradingState.Reducing)
        {
            throw new InvalidOperationException("The sandbox cannot close this position.");
        }
        StrategyConfig? config = runtime.ModuleHost.Strategy(position.StrategyId)?.Config;
        OrderFactory factory = PaperShutdown.CreateFactory(runtime, position.StrategyId, config);
        return PaperShutdown.ClosePosition(runtime, factory, position, RecoveryCloseOnly ? SendRecoveryReduction : null);
    }
}
