# Quiet-Tape Mean Reversion

A long-only hourly mean-reversion strategy document that refuses to trade a
trending tape. It was written for the BYTEX community strategy track and
backtested exactly as submitted; the result below is a loss, reported as run.

## Idea

Mean reversion fails when the "stretch" is really the start of a trend. This
strategy therefore gates the entry on the regime first and the stretch second:

- **Market / timeframe:** BTCUSDT spot (Binance), 1-hour provider candles.
- **Regime gate:** ADX(14) below 20 — the tape is ranging, not trending.
- **Stretch:** z-score of close against its 48-bar mean at or below -2.
- **Trigger:** RSI(14) crossing back above 35 at a bar close, so the bounce
  has started rather than being guessed at the low.
- **Entry timing:** the signal is delayed one bar (`flow.delay`), so the
  signal bar never fills itself.
- **Exit:** z-score recovery to -0.25 (`act.close`), a protective stop
  1.5 × ATR(14) under the fill, or a 48-bar time stop, whichever comes first.
- **Sizing:** `riskPercent` 0.5% of balance measured against the ATR stop
  price, with notional capped at 25% of balance. One position at a time
  (`onlyWhenFlat`, entry/manage phases).
- **Risk brakes:** 12-bar cooldown after any close and a 1.5% daily
  realised-loss limit (percent of free balance, UTC day).

Parameters are conventional values chosen before the backtest was run; no
grid search was used to pick them.

## Data

- Source: Binance Vision public monthly spot klines,
  `data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`,
  January–November 2026 (11 archives, each verified against its published
  `.CHECKSUM` SHA-256).
- Combined file: 8,016 contiguous hourly bars,
  2026-01-01T00:00Z to 2026-11-30T23:00Z open time.
  SHA-256 of the combined open-time CSV:
  `d0176c221ab1ceeaf120a82b92e46206ee60a91a2c7d7d9611516831d744c002`.
- Bar timestamps in the catalog are **close** times (open time + 1 hour), so a
  bar is only visible once it has finished. SHA-256 of the close-time CSV
  that was imported:
  `18f182b1904c5851203b9ed872615bab017625c4cf158bd1f256fdd75cee5af2`.
- The raw data is not redistributed in this directory; download the monthly
  archives from Binance Vision and combine the
  `open_time,open,high,low,close,volume` columns, converting microsecond
  timestamps to milliseconds and adding one hour for close time.
- Instrument definition: BTCUSDT spot, tick 0.01, step 0.00001, min quantity
  0.00001, min notional 5 USDT, maker/taker 0.001. It was added from a JSON
  definition because `catalog fetch-instruments --venue BINANCE` returned
  HTTP 451 (restricted location) from the machine that ran this.

## Reproduce

From the repository root, with the .NET 10 SDK installed and the combined
close-time CSV saved as `btcusdt-1h.csv`:

```bash
dotnet build
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/adyk-code-quiet-tape-mean-reversion/strategy.json

dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog --file btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/adyk-code-quiet-tape-mean-reversion/backtest.json \
  --output ./reports
```

`backtest.json` states the assumptions: 100,000 USDT starting balance, cash
account, netting, `ohlcPath` bar execution, flat 0.1% fee on every fill
(`feeModel: percent, rate: 0.001`), positions closed at the end of the run.
Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
The backtest was run twice; both `result.json` files are identical apart
from run timestamps and elapsed time.

## Result (as run, not cherry-picked)

From `result.json` in this directory, USDT account:

| Figure | Value |
| --- | ---: |
| Bars | 8,016 |
| Orders | 23 |
| Positions | 10 closed, 0 open |
| Win rate | 20% (2 winners, 8 losers) |
| Starting balance | 100,000.00 USDT |
| Ending balance | 98,063.80 USDT |
| Realised P&L | -1,936.20 USDT (-1.94%) |
| Commissions | 495.16 USDT |
| Max drawdown | 1,936.20 USDT (1.94%) |
| Profit factor | 0.11 |
| Sharpe | -2.05 |
| Average duration | 4 h 54 m |

Seven positions left through the ATR stop and three through the z-score
recovery close; the time stop never fired. The honest reading is that on
2026 hourly BTCUSDT the 1.5 ATR stop is reached before the mean reversion
completes, and the 25% notional ceiling binds on every entry, so the
0.5% risk figure is a ceiling the position size rarely reaches. That is the
strategy as designed and measured; it is submitted for its reproducibility
and risk structure, not as a profitable system.

AI assistance was used to write the document and this README; the build,
validation, data import and both backtest runs were executed and verified
locally.
