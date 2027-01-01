<p align="center">
  <img src="https://raw.githubusercontent.com/BYTEX-TRADE/bytex/main/docs/assets/banner.jpg" alt="BYTEX: technology in motion, advantage in result" width="100%">
</p>

<p align="center">
  <a href="https://github.com/BYTEX-TRADE/bytex/actions/workflows/ci.yml"><img src="https://github.com/BYTEX-TRADE/bytex/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
  <a href="https://github.com/BYTEX-TRADE/bytex/releases"><img src="https://img.shields.io/github/v/release/BYTEX-TRADE/bytex?include_prereleases&label=release" alt="Latest release"></a>
  <a href="https://github.com/BYTEX-TRADE/bytex/blob/main/LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue" alt="License: Apache-2.0"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
</p>

# BYTEX

**An event-driven trading engine for .NET. Run one strategy in a backtest, a sandbox or a live trading node.**

Write a strategy in C# or describe it as a graph of typed nodes. Replay it
against historical data, try it with live prices and simulated fills, or
connect it to an exchange account.

**Engine 1.0.3** implements the V2 SDK and strategy document format.
See the [migration guide](https://github.com/BYTEX-TRADE/bytex/blob/main/docs/migration-v2.md) for existing projects and
the [compatibility policy](https://github.com/BYTEX-TRADE/bytex/blob/main/docs/versioning.md) for the public API.
Venue adapters remain beta. Check each venue and account mode independently
before using an account with funds.

The [changelog](https://github.com/BYTEX-TRADE/bytex/blob/main/CHANGELOG.md) covers the execution model, reporting and
archive changes that affect comparisons with earlier backtests.

## Community

Thank you to the DoraHacks community for testing BYTEX Engine and sharing reports, examples and proposed fixes. [View the community acknowledgments for 1.0.2 and earlier releases](https://github.com/BYTEX-TRADE/bytex/blob/main/ACKNOWLEDGMENTS.md).

## Why BYTEX

- **Shared strategy code.** Backtests, sandbox nodes and live nodes use the
  same strategy interfaces. Actual fills depend on venue conditions.
- **Deterministic replay.** A single-threaded runtime processes events in a
  defined order. Pin the engine version, inputs, configuration and random
  seeds to reproduce a backtest.
- **No floating-point money.** Prices, quantities, and balances are fixed-point
  `decimal` values with explicit precision.
- **Multi-venue, multi-strategy.** Run several strategies across several venues
  in one process, with a shared portfolio and risk layer.
- **Pluggable integrations.** Exchanges and data providers are adapters built
  on one SDK. Add a venue without touching the engine.
- **Plain .NET.** Write, debug and test C# strategies with your usual tools.

## Capabilities

| Area | What is included |
|---|---|
| Strategy SDK | `RuntimeModule` and `Strategy` base classes, lifecycle and event handlers, typed configuration, order factories, cache, portfolio, timers and indicators |
| Orders | Market, limit, stop, trailing, if-touched and market-to-limit orders. GTC, IOC, FOK, GTD and DAY durations. Post-only, reduce-only and iceberg orders, brackets, OCO, OTO and OUO contingencies, emulated triggers and TWAP execution. |
| Backtesting | Bar, quote, trade and order book replay, liquidity limits, slippage and fee models, perpetual funding, margin and liquidation, performance reports, batch runs and parameter sweeps |
| Trading nodes | Live or simulated execution, startup and periodic reconciliation, Redis or PostgreSQL state storage and a local control channel for monitoring, cancellation, flattening and risk limits |
| Risk | Precision, size, notional, rate, cash and margin checks. Exposure and position limits, working order caps, a trading halt and a loss limit that includes unrealized losses. |
| Strategy documents | A typed graph of market data, indicators, conditions, actions, risk rules and events. Validate a document, set position sizing limits and run the same graph in a backtest or trading node. |
| Venues | Binance (spot, USDⓈ-M and COIN-M futures), Bitget (spot and perpetuals), Bybit (spot, linear and inverse contracts, options), Gate (spot, perpetuals and delivery futures), Hyperliquid (perpetuals), Kraken and KuCoin (spot and futures), OKX (spot, swaps and dated futures) |
| Data | Parquet market archives, CSV import, S3-compatible storage, Databento and Tardis historical data |
| Tooling | `bytex` CLI, Docker image, notebooks and a plugin SDK |

## Compatibility and venue checks

Engine 1.0.1 establishes the public API baseline for 1.x. The
[roadmap](https://github.com/BYTEX-TRADE/bytex/blob/main/docs/roadmap.md) covers earlier milestones and the
[API snapshots](https://github.com/BYTEX-TRADE/bytex/tree/main/api/) list the types and members covered by the compatibility
policy. Simulator corrections can change backtest results. See the
[reference backtests](https://github.com/BYTEX-TRADE/bytex/blob/main/examples/reference/README.md) for worked comparisons.

The [venue checks](https://github.com/BYTEX-TRADE/bytex/blob/main/docs/integrations/README.md) compare recorded responses
with public listings and candle data. They use no account credentials and
place no orders. Authenticated trading requires separate verification for
each venue and account mode.

## Quick start

With the .NET 10 SDK installed, run the EMA crossover example from source.
The example generates its own market data and requires no venue account.

```bash
git clone https://github.com/BYTEX-TRADE/bytex.git
cd bytex
dotnet build
dotnet run --project examples/Bytex.Examples -- backtest-ema-cross
```

For NuGet and GitHub release packages, see the
[installation guide](https://github.com/BYTEX-TRADE/bytex/blob/main/docs/getting-started/installation.md).
The simplified strategy below shows how the
[full example](https://github.com/BYTEX-TRADE/bytex/blob/main/examples/Bytex.Examples/Strategies/EmaCross.cs) uses two
moving averages to open and close a position.

```csharp
public sealed record EmaCrossConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public int FastPeriod { get; init; } = 10;
    public int SlowPeriod { get; init; } = 20;
    public decimal TradeSize { get; init; } = 1m;
}

public sealed class EmaCross : Strategy<EmaCrossConfig>
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;

    public EmaCross(EmaCrossConfig config) : base(config)
    {
        _fast = new ExponentialMovingAverage(config.FastPeriod);
        _slow = new ExponentialMovingAverage(config.SlowPeriod);
    }

    protected override void OnStart()
    {
        RegisterIndicatorForBars(Config.CandleSeries, _fast);
        RegisterIndicatorForBars(Config.CandleSeries, _slow);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (!_fast.IsInitialized || !_slow.IsInitialized)
        {
            return;
        }

        var instrument = Cache.Instrument(Config.MarketKey)!;
        var quantity = instrument.MakeQuantity(Config.TradeSize);

        var own = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId);
        // A position no strategy claimed, such as one found at the venue after a restart, is not added to.
        var unclaimed = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId.External);

        if (_fast.Value > _slow.Value && own.Count == 0 && unclaimed.Count == 0)
        {
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity));
        }
        else if (_fast.Value < _slow.Value && own.Any(position => position.IsLong))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }
}
```

The same class runs in a `BacktestEngine`, in a sandbox, or in a live
`TradingNode`. Full walkthroughs are in [docs/getting-started](https://github.com/BYTEX-TRADE/bytex/tree/main/docs/getting-started/).

## Command line

The `Bytex.Cli` .NET tool runs backtests and trading nodes from JSON.
From the repository root, try the built-in strategy documents without
downloading market data or loading a plugin.

```bash
dotnet run --project src/Bytex.Cli -- documents examples --out ./documents
dotnet run --project src/Bytex.Cli -- documents validate --document ./documents/ema-cross.json
```

The [CLI guide](https://github.com/BYTEX-TRADE/bytex/blob/main/docs/getting-started/cli.md) covers importing candles,
loading plugins and running a node. Match the market and candle series in
your catalog to the selected configuration. For example, both
`backtest-ema-cross.json` and `backtest-document.json` use one-minute
BTCUSDT bars on `SIM`. The `sandbox-binance-ema-cross.json` example uses
Binance market data and simulated execution.

## Repository layout

```
src/Bytex.Core                  domain model, messaging, clock, cache, portfolio, engines, Strategy SDK, adapter SDK, plugins
src/Bytex.Indicators            technical indicators
src/Bytex.Documents             strategy documents, validation and execution
src/Bytex.Data                  Parquet data catalog, CSV loaders
src/Bytex.Backtest              simulated venues, backtest engine and node, reports
src/Bytex.Live                  trading node, event loop, network infrastructure, sandbox execution
src/Bytex.Adapters.*            Binance, Bitget, Bybit, Databento, Gate, Hyperliquid, Kraken, KuCoin, OKX, Tardis
src/Bytex.Persistence.Postgres  PostgreSQL state persistence
src/Bytex.Persistence.Redis     Redis state persistence
src/Bytex.Persistence.S3        the data catalog on S3-compatible object storage
src/Bytex.Cli                   the bytex command-line tool
examples/                       example strategies, configurations and the notebook
tests/                          unit and integration tests, eight projects
docs/                           getting started, concepts, integrations, design notes, requirements, roadmap
```

## Contributing

Contributions are welcome. Please read [CONTRIBUTING.md](https://github.com/BYTEX-TRADE/bytex/blob/main/CONTRIBUTING.md)
first. Security issues should be reported as described in
[SECURITY.md](https://github.com/BYTEX-TRADE/bytex/blob/main/SECURITY.md).

## License

BYTEX is licensed under the [Apache License, Version 2.0](https://github.com/BYTEX-TRADE/bytex/blob/main/LICENSE).
Third-party components are listed in [THIRD-PARTY-NOTICES.md](https://github.com/BYTEX-TRADE/bytex/blob/main/THIRD-PARTY-NOTICES.md).

## Disclaimer

BYTEX is software for building trading systems. It is not investment advice,
and it does not guarantee any trading outcome. Trading financial instruments
involves risk of loss. You are solely responsible for any strategy you run and
any account you connect.
