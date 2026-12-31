# ADX-gated Z-score range snapback

**Author:** `@fengke930712-oss`  
**Engine:** BYTEX 1.0.1 (`0cc833d`), .NET SDK `10.0.405`, Windows 10 Pro 22H2 x64  
**Track:** DoraHacks Bytex Hackathon — Community strategy

## Trading idea

Mean reversion only where mean reversion has a statistical edge: a non-trending regime.

1. **Statistical oversold excursion.** `ind.zscore` measures how many standard deviations the 1-bar SMA of the close (i.e. the close itself, represented as a `Series`) sits from its 30-bar rolling mean. A reading below `-1.8` marks an unusually stretched downside deviation.
2. **Regime gate.** `ind.adx(14)` below `25` confirms the market is not in a strong directional trend. Without this gate, a z-score dip in a trending market is a falling knife rather than a snapback candidate.
3. **Entry.** Both conditions feed `cond.all` → `act.order` market buy, `percentOfBalance = 10` with a `200000 USDT` notional ceiling, `onlyWhenFlat = true` so at most one position is open.
4. **Risk.** `risk.exit` places a protective stop `1.2 × ATR(14)` below the entry, a `1.5R` take profit, trails the stop to breakeven after `1R`, and closes after 24 bars if neither side has been reached. A 5-parameter surface (`zPeriod`, `zEntry`, `adxPeriod`, `adxCap`, `stopAtr`, `balancePct`) keeps the strategy tunable without curve-fitting a dataset.

Why this is not a parameter tweak of the shipped examples: the shipped `ema-cross`, `breakout-retest` and `support-bounce` documents are trend/level breakout strategies driven by `cond.cross` on moving averages or ranges. This document's entry is a **two-condition statistical z-score + ADX regime conjunction** (`ind.zscore`, `ind.adx`, `cond.compare`, `cond.all`), with an entry-anchored ATR stop and a 24-bar time stop.

## Market, data and seed

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute `last` bars, generated with the engine's deterministic `TestData.RandomWalkBars` (5000 bars, 2025-01-01T00:01:00Z → 2025-01-04T11:20:00Z).
- Fixing the bar count and dataset generator is sufficient to reproduce: `TestData.RandomWalkBars` is deterministic for a given instrument, candle series and length. No subscription data, no external files.
- Starting balances: `1,000,000 USDT` and `10 BTC` on `SIM` (cash account). Fees and fills are the engine's default simulated venue settings.

## Exact commands to reproduce

From the repository root (`0cc833d`):

```bash
# 1. Build
dotnet build

# 2. Generate the deterministic sample catalog (5000 bars)
dotnet run --no-build --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. Validate the strategy document with the CI validator
dotnet run --no-build --project src/Bytex.Cli -- documents validate \
  --document examples/community/fengke930712-oss-zscore-range-snapback/strategy.json

# 4. Run the backtest
dotnet run --no-build --project src/Bytex.Cli -- backtest \
  --config examples/community/fengke930712-oss-zscore-range-snapback/backtest.json \
  --output ./reports
```

The engine writes `reports/zscore-range-snapback/result.json`; the copy committed alongside this README is the unmodified output of step 4.

## Reported figures (from `result.json`)

| Figure | Value |
|---|---|
| Iterations | 5000 |
| Total orders | 241 |
| Total positions | 77 (closed 77, open 0) |
| Faulted strategies | 0 |
| Win rate | 22.1 % (17 winners, 60 losers) |
| USDT start / end | 1,000,000.00 / 985,182.76747632 USDT |
| USDT net PnL | -14,817.23252368 USDT (-1.48 %) |
| Fees | 15,281.25090841 USDT |
| Max drawdown (USDT) | 14,889.04467437 (1.49 %) |
| BTC balance | 10.00 → 10.00 BTC |

Currency and units: account balances and costs are quoted in **USDT** and **BTC**; position quantities are in **BTC**; prices are **USDT per BTC**.

## Honest interpretation

On this synthetic random walk the strategy is **not profitable** (-1.48 % net, with 15,281.25 USDT in taker fees against 14,817.23 USDT of net loss). That is a meaningful finding, not a hidden defect: the random walk has no persistent mean-reverting regime for ADX to identify, so the regime gate admits entries that are statistically indistinguishable from noise while paying taker fees on every leg. The value of this submission is the **reproducible, instrumented demonstration** of a two-indicator regime-gated document strategy with ATR-based protective exits, time stop and explicit cost accounting — and a clear negative result on data without a regime edge, which is exactly the kind of evidence a reviewer can verify rather than take on trust.

A reviewer can confirm every number above by running the four commands and comparing `result.json` (`totalOrders`, `totalPositions`, `trades`, `accounts`).
