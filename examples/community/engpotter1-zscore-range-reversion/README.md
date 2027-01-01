# Z-score range reversion (BTCUSDT, 15-minute bars)

Fade a stretched price only when the market is not trending, and take the money back when price returns to its own mean. The entry is a 96-bar z-score (24 hours of 15-minute bars) below -2; the filter is ADX(14) below 25; the exit is the z-score back above -0.2, a 4-ATR stop, or a 24-hour time stop. After a losing trade the strategy stands aside for 96 bars.

## Market and timeframe

- Instrument: BTCUSDT spot, 15-minute candles built from Binance 1-minute klines.
- Data window: 2026-07-01 00:00 UTC to 2026-11-30 23:45 UTC, 14,688 bars.
- The data is real venue data, not synthetic: monthly kline archives from Binance's public data bucket.

## The idea

A z-score measures how far the last close sits from its own recent average, in units of its own recent volatility. A reading below -2 means price has moved two standard deviations from its 24-hour mean, which in a ranging market is more often a stretch than the start of a new trend. The ADX filter is what makes that assumption testable: ADX(14) below 25 says the market is not in a directional move, so a fade is a fade and not a fight against a trend. The exit is the same measurement returning to normal, which is the thesis stated as an exit condition rather than as a profit target.

## Entry, exit, sizing

| Rule | Value |
| --- | --- |
| Entry | z-score(96 bars) < -2 and ADX(14) < 25 and no cooldown, long only, one position at a time |
| Exit | z-score > -0.2 (mean reverted), or stop at 4 ATR from entry, or 24 hours (96 bars) in the trade |
| Sizing | 1% of free balance in notional per trade |
| Cooldown | 96 bars after a losing trade closes |
| Fees | taker 0.1% on both sides, as the SIM venue applies |

Every parameter above is exposed in `strategy.json` (`zPeriod`, `zEntry`, `adxCap`, `atrMult`, `zExit`, `riskPct`, `timeStop`, `coolBars`), so each one can be varied and re-run without editing the graph.

## Result over the window

45 round trips, 10 winners and 35 losers, 22.2% win rate.

| Figure | Value |
| --- | --- |
| Starting balance | 1,000,000.00 USDT |
| Ending balance | 996,988.81 USDT |
| Realized PnL | -3,011.19 USDT (-0.30%) |
| Commissions | 898.69 USDT |
| Maximum drawdown | 3,011.19 USDT (0.30%) |
| Profit factor | 0.08 |
| Average trade duration | 6h 29m |

These are the figures in `result.json`, produced by the configuration in `backtest.json`.

## What the result shows

The strategy loses money over this window, and the reason is visible in the trade list: the losses are full stop-outs at 4 ATR while the wins are small returns to the mean. Fading a two-sigma stretch on BTCUSDT 15-minute bars, filtered by ADX, did not have an edge in the second half of 2026: the market spent the period chopping inside a range (58,646 to 59,612 over five months) and the extremes it produced were mostly the start of the next leg, not noise to be faded. The commissions (898.69 USDT) are about 30% of the loss; the rest is the entry itself.

It is published as a reproducible baseline rather than as a profitable system. The value in it is that the thesis is stated precisely enough to be falsified, and the falsification is in the numbers rather than in the prose.

## Reproducing it

Build the engine from the repository root (`dotnet build`), then prepare the catalog. The bars are the Binance monthly kline archives for 2026-07 to 2026-11:

```sh
for m in 2026-07 2026-08 2026-09 2026-10 2026-11; do
  curl -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m/BTCUSDT-1m-$m.zip"
  unzip -o "BTCUSDT-1m-$m.zip"
done
```

Aggregate each month's 1-minute rows into 15-minute bars (open of the first bar, highest high, lowest low, close of the last bar, summed volume) into one CSV with columns `timestamp,open,high,low,close,volume` and microsecond timestamps, then import it:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument -p ./catalog -f instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog \
  -f btcusdt-15m.csv -k bars -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_us --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
```

`instrument.json` is the SIM BTCUSDT instrument definition the engine's own examples write (`examples/Bytex.Examples -- write-sample-catalog` produces one); the catalog has to carry the instrument under the key `bx-market:v2/SIM/BTCUSDT` because the backtest venue in `backtest.json` is `SIM`, and an order on an instrument key from another venue is denied.

Validate the document and run the backtest from this directory:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config backtest.json --output ./reports
```

The engine writes `reports/zscore-range-reversion/result.json`. Rerunning the same configuration over the same catalog reproduces the figures above exactly; the run is deterministic and uses no wall clock and no network.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | The strategy document (version 2 format) |
| `backtest.json` | The runnable configuration, relative paths, `SIM` venue, 1,000,000 USDT and 10 BTC starting balances |
| `result.json` | The engine's result for that configuration |
| `README.md` | This file |
