# Volume-climax absorption reclaim

Community strategy entry for the Bytex Open-Source Trading Engine Hackathon.

## Trading idea

Capitulation flushes on BTC spot tend to print a burst of aggressive selling: a new local low, a close far below the recent mean, and weak volume-weighted money flow. Buying the low itself catches falling prices. This strategy waits for evidence that the selling was absorbed: after such a flush bar, it buys only when a later bar closes back above the previous bar's high.

Market: `bx-market:v2/SIM/BTCUSDT` spot, 1-minute provider candles.
Direction: long only (spot cash account).

## Rules

Flush bar (arms the setup through a latch that stays armed until a position opens):

1. The bar's low is at or below the lowest low of the previous 20 bars (`lowLookback`).
2. The close z-score over 50 bars (`zPeriod`) is at or below -2 (`zStretch`).
3. The 14-bar money flow index (`mfiPeriod`) is at or below 25 (`mfiCap`).

Entry (market buy, only when flat):

4. The setup is armed and the close crosses above the previous bar's high.
5. ADX(14) is below 35 (`adxCap`), so entries in strong trends are skipped.
6. The cooldown after a losing trade (30 bars) and the daily loss limit (3% of balance, UTC day) both allow a new entry.

Position sizing: 0.5% of balance at risk between the entry and the stop (`riskPercent`), capped at 25% of balance.

Exits:

- Stop: the previous bar's low minus 0.5 ATR(14).
- Target: 2R.
- Trail: stop moves to breakeven after 1R.
- Time stop: 240 bars.

Known limitation: the latch is not time-limited. If no reclaim follows a flush, the setup stays armed until a later close crosses above the previous bar's high, which can be many bars after the flush.

## Data

Generated locally with the engine's sample catalog writer (deterministic random-walk minute bars, seed 7, start price 50,000, 20,000 bars, 2025-01-01 00:01 UTC to 2025-01-14 21:20 UTC):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

SHA-256 of the catalog files:

| File | SHA-256 |
| --- | --- |
| `catalog/bars/.../commits/5b592c97dd8f4698bccd17db68f8276c.json` | `9d4075c99867edafd4c826b1aed20f0d88bd9f514496e96f14046e43e86f3d9c` |
| `catalog/bars/.../segments/36d4135b7dec44e4a281108f5c1d9adc.parquet` | `360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93` |
| `catalog/instruments/bx-market%3Av2%2FSIM%2FBTCUSDT.json` | `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a` |

Engine: BYTEX-TRADE/bytex commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (v1.0.1-2), .NET SDK 10.0.405.

## Reproduce

Copy this directory to `examples/community/xoqls0720-volume-climax-absorption-reclaim/` in the engine checkout, generate the catalog there as above, then from that directory:

```sh
dotnet run --project ../../../src/Bytex.Cli -- documents validate --document strategy.json --catalog ./catalog
dotnet run --project ../../../src/Bytex.Cli -- backtest --config backtest.json --output ./reports
```

`backtest.json` uses paths relative to this directory. Starting balances: 100,000 USDT and 0 BTC. Fees are the SIM instrument defaults (maker 0.1%, taker 0.1%). No parameter overrides and no seed in the configuration; the data seed is the generator default (7).

## Result

From `result.json` of that run (currency USDT):

| Figure | Value |
| --- | ---: |
| Fills | 181 |
| Orders | 216 |
| Positions (closed) | 72 (71) |
| Win rate (closed positions) | 30.99% (22 winners, 49 losers) |
| Total P&L | -3,099.22225865 USDT (-3.10%) |
| Commissions | 3,521.18166136 USDT |
| Max drawdown | 3,352.27725317 USDT (3.35%) |
| Sharpe / Sortino | -15.45 / -11.42 |
| Profit factor | 0.35 |
| Ending USDT balance | 72,589.44109837 (the rest is held as 0.256826 BTC in the open position) |

The result is negative on this synthetic series, mostly because commissions (3,521 USDT) exceed the gross result. It is reported as measured. A second run produced identical `fills.csv`, `orders.csv`, `positions.csv` and `equity_USDT.csv`; `result.json` differs only in the wall-clock fields `runStarted`, `runFinished` and `elapsedSeconds`.

This synthetic random walk is not market data and the figures say nothing about live performance.
