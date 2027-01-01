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
    private readonly Dictionary<MarketKey, (Bar Close, long Version)> _cleanupBars = new();
    private readonly Dictionary<MarketKey, long> _recoveryBarVersions = new();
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
        return _cleanupBars.TryGetValue(id, out var bar) ? ("bar", bar.Version) : null;
    }

    // Recovery must not match retained orders. Only a scoped reduction, after cancellation,
    // can consume fresh provider candles. Replaying a candle would replenish its volume.
    private void ApplyRecoveryBar(MarketKey id)
    {
        if (!_cleanupBars.TryGetValue(id, out var bar) || CurrentQuote(id) is not null ||
            _config.MatchAgainstBook && CurrentBook(id) is { UpdateCount: > 0 } ||
            _recoveryBarVersions.TryGetValue(id, out var previous) && bar.Version == previous)
        {
            return;
        }
        _recoveryBarVersions[id] = bar.Version;
        _exchange.ProcessBar(bar.Close);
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
