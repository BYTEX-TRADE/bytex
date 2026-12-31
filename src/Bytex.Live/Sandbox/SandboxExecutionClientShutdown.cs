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
        long clearedAt = long.MinValue;
        if (_config.MatchAgainstBook && CurrentBook(id) is { UpdateCount: > 0 } book)
        {
            if (book.BestBidPrice is not null || book.BestAskPrice is not null) { return ("book", book.UpdateCount); }
            // An empty snapshot invalidates earlier quotes and candles. It supplies no depth itself.
            clearedAt = book.TsLast.Value;
        }
        if (!RecoveryCloseOnly && _cleanupTouches.TryGetValue(id, out var touch)) { return touch; }
        if (CurrentQuote(id) is { } quote && quote.EventTime.Value > clearedAt)
        {
            return ("quote", _recoveryQuoteVersions.TryGetValue(id, out var versions)
                ? versions.Bid + versions.Ask : quote.EventTime.Value);
        }
        return _cleanupBars.TryGetValue(id, out var bar) && bar.EventTime.Value > clearedAt ? ("bar", bar.EventTime.Value) : null;
    }

    // Recovery must not match retained orders. Only a scoped reduction, after cancellation,
    // can consume fresh provider candles. Replaying a candle would replenish its volume.
    private void ApplyRecoveryBar(MarketKey id)
    {
        if (CleanupLiquidityVersion(id)?.Source != "bar" || !_cleanupBars.TryGetValue(id, out var bar) ||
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
        var factory = new OrderFactory(runtime.ModuleHostId, position.StrategyId, runtime.Clock,
            runtime.Cache.Orders(strategyId: position.StrategyId).Count + 1000);
        return PaperShutdown.ClosePosition(runtime, factory, position, RecoveryCloseOnly ? SendRecoveryReduction : null);
    }
}
