# RSI dip in an uptrend

A trend-filtered mean-reversion entry as a Bytex strategy document (JSON, no C#).

## Idea

Short-term dips inside an uptrend are bought only when momentum has actually
cooled and a reversal candle confirms buyers stepped back in — instead of
catching every downtick or chasing breakouts.

- **Market / input:** SIM BTCUSDT, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Trend filter:** close above the 50-period EMA (`trendPeriod`).
- **Dip condition:** RSI(14) below 52 (`rsiDip`) — on 1-minute bars a reading
  under the midline while price still holds above the trend EMA is the dip;
  a classic sub-40 reading never co-occurs with an intact uptrend in the
  sample data (verified: threshold 48 produced zero entries, 52 produced 15).
- **Reversal confirmation:** a bullish engulfing bar **or** a bullish pin bar
  on the same bar.
- **Entry:** market buy, fixed 0.25 BTC (`size`), only when flat; one position
  at a time (entry/manage phases).
- **Exit / risk:** `risk.exit` with a stop 1.5 ATR (`atrMult`) below entry, a
  2R target, a breakeven trail after 1R, and a 240-bar time stop.

All five values above are document parameters, so a reviewer can sweep them
with `parameterOverrides` in the backtest config.

## Reproduce

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (main, 14 Dec 2026).
.NET SDK 10.0.405 on Ubuntu 24.04.

Data is the repository's seeded synthetic catalog — no download, no
subscription, identical on every machine: `write-sample-catalog` generates
5,000 one-minute bars from `TestData.RandomWalkBars` (seed 7, start price
50,000, period 2025-01-01T00:01Z to 2025-01-04T11:20Z).

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/segoku916-rsi-dip-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/segoku916-rsi-dip-trend/backtest.json --output ./reports
```

`backtest.json` starts a SIM cash account with 1,000,000 USDT + 10 BTC, no
parameter overrides (document defaults), engine-default fill/fee models.

## Result (result.json)

Figures a reviewer can check against `reports/segoku916-rsi-dip-trend/result.json`:

| Figure | Value |
|---|---|
| Iterations | 5,000 bars |
| Orders | 46 |
| Positions | 15 (15 closed, 0 open; 4 winners / 11 losers, win rate 26.7%) |
| USDT ending balance | 999,648.22 (start 1,000,000) |
| Realized PnL | −351.78 USDT (−0.04%) |
| Commissions | 398.21 USDT |
| Max drawdown | 368.64 USDT (0.04%) |

Honest note: on a seeded random walk there is no edge to find, and the
strategy loses roughly its fees — the point of the entry is a runnable,
risk-managed document whose numbers reproduce exactly, not a profit claim.
The drawdown staying at 0.04% with a 1.5 ATR stop and 2R target is the
behaviour worth checking.
