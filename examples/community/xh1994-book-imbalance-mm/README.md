# L2 Order-Book Imbalance Passive Liquidity Strategy (`xh1994-book-imbalance-mm`)

## Trading Idea

Short-horizon limit-order-book imbalance across multiple resting depth levels reflects asymmetric liquidity supply before the mid-price adjusts, while simultaneously exposing passive liquidity providers to **adverse selection** whenever heavy visible bid depth is spoofed ahead of informed seller sweeps. Unlike candle-only or single-level quote rules, this C# strategy registers `Bytex.Indicators.BookImbalance` (`IOrderBookIndicator`, 5 depth levels per side) directly against the engine's assembled `BookType.L2` order book (`RegisterIndicatorForOrderBook` + `SubscribeOrderBookDeltas`).

The strategy acts primarily as a passive liquidity provider (`postOnly: true` limit orders, `86.1%` Maker fill share) while reading live inventory cost basis directly from `Cache.PositionsOpen` and enforcing spread, micro-volatility, trend-anchor, inventory-cap, and adverse-excursion gates so it survives toxic order-flow sweeps without hitting session drawdown limits.

## Market & Input Data

- **Instrument**: `bx-market:v2/SIM/BTCUSDT` (`Spot` `CurrencyPair`, tick size `0.01 USDT`, lot step `0.000001 BTC`, minimum order quantity `0.001000 BTC`, maker fee `0.02%` / `0.0002`, taker fee `0.05%` / `0.0005`).
- **Evaluation Window**: `2025-02-01T00:00:00Z` to `2025-02-07T23:58:55Z` (7 UTC days).
- **Input Streams**:
  - `book_deltas`: `3,360` 5-level L2 order-book snapshots (`36,960` `OrderBookDelta` rows at 3-minute intervals).
  - `trades`: `4,569` stochastic aggressor `TradeTick` prints consuming FIFO resting queue liquidity at the touch (`41,529` total dispatched elements), including elevated informed-seller sweep probability during spoofed-bid adverse-selection episodes.
- **Venue Configuration**: `SIM` (`AccountType.Cash`, `OmsType.Netting`, `BookType.L2`, starting balance `100,000.00 USDT`, `probFillOnLimit: 0.72`, `probSlippage: 0.15`, `fillModelSeed: 42`).

## Signal, Entry, Exit & Risk Rules

1. **Multi-Level Imbalance Signal**:
   - Computes 5-level depth share `BookImbalance(5).Value = (BidSize - AskSize) / (BidSize + AskSize)` in `[-1, +1]`, smoothed by an `ExponentialMovingAverage(4)` (`imbalanceEmaPeriod: 4`) to filter single-snapshot flicker.
2. **Microstructure Regime Gates**:
   - **Spread Gate**: Top-of-book spread `ask - bid` must lie within `[4, 120]` ticks (`0.04 USDT` to `1.20 USDT`). Wide-spread shock regimes automatically cancel resting buy quotes.
   - **Micro-Volatility Gate**: Rolling 24-update mean absolute mid-price change (`RollingWindow(24)`) must be `<= 65.0 USDT`.
   - **Trend Anchor**: Mid-price must not sit more than `80.0 USDT` below `EMA(24)` of mid-price (`trendPullbackAllowanceUsdt: 80.0`), avoiding catching steep distribution cascades.
3. **Passive Maker Entry & Queue Preservation**:
   - When all gates hold, `BookImbalance >= 0.32`, and `EMA(BookImbalance) >= 0.22`, submits a passive `postOnly: true` Buy `LimitOrder` at `BestBidPrice` for `0.25 BTC` (`orderSizeBtc`), capped by `maxInventoryBtc = 0.50 BTC` (requiring at least `0.125 BTC` remaining capacity so partial fills never leave unmarketable sub-minimum dust).
   - Resting buy quotes are left untouched unless the touch drifts by at least `25` ticks (`requoteDriftTicks: 25`, `0.25 USDT`) to preserve FIFO queue priority.
4. **Exit & Adverse-Excursion Risk Controls**:
   - **Passive Take-Profit / Imbalance-Flip Scratch**: Queries `Cache.PositionsOpen` for `AvgPxOpen` and rests a `postOnly: true` Sell `LimitOrder` for open long inventory at `max(BestAskPrice, avgEntry * (1 + 22 bps))` (`targetProfitBps: 22.0`). If 5-level `BookImbalance <= -0.30`, tightens the passive ask quote to `max(BestAskPrice, avgEntry * (1 + 6 bps))` so round-trip maker fees (`4 bps`) remain covered.
   - **Hard Stop-Loss, Emergency Flip & Time Stop**: Immediately cancels resting orders, flattens via taker `Market` sell, and returns early (preventing same-tick re-entry) if `BestBidPrice <= avgEntry * (1 - 22 bps)`, if `BookImbalance <= -0.58` while underwater beyond `6 bps`, or if held for `48` updates (`2h 24m`) without profit. Protective flattens and losing closes (`OnPositionClosed` with `RealizedPnl < 0`) enforce a `10`-update entry cooldown (`cooldownUpdates: 10`).
   - **Session Drawdown Circuit Breaker**: Halts trading and flattens open inventory if mark-to-market account equity drops `1,500.00 USDT` from peak (`maxSessionDrawdownUsdt: 1500.0`).

## Reproduce the Run

Tested against Bytex Engine `v1.0.1` (commit `0cc833d`). Run all commands from the **repository root**:

### 1. Build the strategy plugin assembly

```sh
dotnet build examples/community/xh1994-book-imbalance-mm/Xh1994.BookImbalanceMm.csproj -c Release -o ./plugins/xh1994-book-imbalance-mm
```

### 2. Generate the deterministic L2 order-book & trade catalog

`Program.cs` uses a platform-independent integer SplitMix64 generator (`seed = 20261223`, `snapshots = 3360`) modeling balanced flow, genuine accumulation/distribution, wide-spread shocks, and spoofed-bid adverse-selection sweeps, running `MarketArchive.Check()` before exiting:

```sh
dotnet run --project examples/community/xh1994-book-imbalance-mm/Xh1994.BookImbalanceMm.csproj -c Release -- write-catalog ./catalog-book-imbalance 3360 20261223
```

### 3. Run the backtest via `Bytex.Cli`

```sh
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/xh1994-book-imbalance-mm/backtest.json --output ./reports
```

The engine writes `./reports/xh1994-book-imbalance-mm/result.json`, matching the checked-in `result.json` (excluding wall-clock `runStarted`/`runFinished`/`elapsedSeconds` metadata).

## Key Figures to Verify (`result.json`)

| Metric | Value | Unit / Notes |
| --- | --- | --- |
| Dispatched iterations | `41,529` | `36,960` L2 deltas + `4,569` stochastic trade ticks |
| Simulation capabilities applied | `bookDepth`, `partialFills` | L2 depth walking, `probFillOnLimit: 0.72`, `probSlippage: 0.15` |
| Total orders / fills | `694` orders / `294` fills | `127` filled, `567` canceled, `0` rejected; `253` Maker fills (`86.1%`), `41` Taker fills (`13.9%`) |
| Closed positions | `59` (`0` open) | `38` winners, `21` losers (`64.41%` win rate) |
| Starting balance | `100,000.00` | `USDT` |
| Final account balance | `100,687.74979622` | `USDT` |
| Net realized PnL | `+687.74979622` (`+0.6877%`) | `USDT` (after `1,347.73813605 USDT` commissions & slippage) |
| Total commissions paid | `1,347.73813605` | `USDT` |
| Maximum drawdown | `740.71296008` (`0.7356%`) | `USDT` |
| Sharpe / Sortino / Profit factor | `3.42` / `6.47` / `1.3201` | Expectancy `+11.6568 USDT` per closed position |
