# Supertrend RSI pullback re-entry

Long-only BTCUSDT strategy on 4-hour bars, submitted by GitHub user `suritri`.

## Idea

Entering on a Supertrend flip alone buys the first expansion bar. This
strategy instead waits for a shallow pullback inside an established uptrend:
RSI dips while price holds above the Supertrend line, and the entry triggers
when RSI recovers. The Supertrend line doubles as the invalidation level, so
the stop is defined by the same structure that defines the regime.

## Rules

- Regime: Supertrend(10, 4) direction is bullish and EMA(50) slopes up
  (slope over 5 bars greater than zero).
- Setup (latched): RSI(14) dips below 45 while the close stays above the
  Supertrend line. The latch resets if Supertrend flips bearish.
- Entry: RSI(14) back above 50 with the setup latched and the regime still
  bullish. Long only, one position at a time (`onlyWhenFlat`, entry/manage
  phases).
- Sizing: risk 1% of balance to the stop (`riskPercent`).
- Stop: Supertrend line at entry minus 0.5 x ATR(14).
- Target/exit: 2R target, breakeven trail after 1R, market exit if
  Supertrend flips bearish, 90-bar time stop.
- Cooldown: 12 bars after a losing exit before a new entry.

## Data

- 3,000 BTCUSDT 4-hour bars, 2025-08-08T08:00Z to 2026-12-21T04:00Z,
  downloaded 2026-12-21 from the Binance public data API
  (`https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=4h`,
  three paged requests of 1,000 bars). Bars are imported under the SIM venue
  instrument so the run needs no venue account; prices are the real Binance
  spot series.
- CSV (timestamp,open,high,low,close,volume; unix_ms) SHA-256:
  `987c3c75ba5a485e94877327c27e8c624a3f718ac9b13210e59f2fbdeed3e95c`
- Engine commit: `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d` (Engine 1.0.1),
  .NET SDK 10.0.100.
- Starting balances: 100,000 USDT, 0 BTC. Engine default SIM fees/fills.

## Reproduce

From the repository root:

```sh
# 1. Download the bars (three pages of 1,000) and write btcusdt-4h.csv with
#    header timestamp,open,high,low,close,volume (unix_ms timestamps).
# 2. Create a catalog with the SIM instrument, then import the bars:
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
# 3. Validate and backtest:
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/suritri-supertrend-rsi-pullback/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/suritri-supertrend-rsi-pullback/backtest.json \
  --output ./reports
```

Validation result: `valid (0 warnings)`, with and without `--catalog`.

## Results (engine output, `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2025-08-08T08:00Z -> 2026-12-21T04:00Z (3,000 bars) |
| Orders / positions | 45 / 13 closed, 0 open |
| Win rate | 38.5% (5 winners, 8 losers) |
| USDT start -> end | 100,000.00 -> 101,655.84 |
| PnL | +1,655.84 USDT (+1.66%), fees 1,016.38 USDT |
| Max drawdown | 4,654.29 USDT (4.41%) |
| Sharpe / Sortino | 0.23 / 0.36 |
| Profit factor / expectancy | 1.27 / +127.37 USDT |

Honest caveats: 13 trades is a small sample and the drawdown is larger than
the total profit. A parameter neighbourhood check on the same data was run
before choosing the submitted defaults, and most neighbours lose money:
Supertrend multiplier 3 gives -5,597.96 USDT (10 trades), multiplier 2 gives
about -6,716 USDT, RSI dip 50 gives -11,075.77 USDT, EMA 100 gives
-6,332.53 USDT. The submitted multiplier 4 was picked from that check, so
the headline figure is in-sample and should not be read as an edge claim.
The value of the entry is the documented, reproducible document graph:
regime latch, pullback setup, risk-percent sizing and bracket exits composed
from catalog nodes.

## AI disclosure

This strategy document, backtest configuration and README were drafted with
AI assistance (Muse) and then validated and backtested by running the
engine locally; all figures above are copied from that engine run.
