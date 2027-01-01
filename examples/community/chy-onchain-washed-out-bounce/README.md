# Washed-out bounce

A long-only mean-reversion entry that refuses to catch a falling knife. It buys
only when four things line up on the same 15-minute BTC/USDT bar:

1. **Uptrend regime** — close above the 200-bar EMA (about 50 hours), so the
   dip is a pullback inside an uptrend, not a leg of a downtrend.
2. **Washed out** — RSI(14) below 32.
3. **Stretched** — close below the lower Bollinger band (20, 2σ).
4. **Rejected** — a bullish pin bar (lower wick at least 60% of the bar range,
   body at most 35%), so sellers pushed price down inside the bar and lost.

Exit is a bracket submitted with the entry: target at the **upper** Bollinger
band, stop **2 × ATR(14) under the entry close**. The stop is anchored to the
entry price, not to the lower band — my first version anchored it to the band
(`lower − 0.5 ATR`) and every position stopped out on the entry bar, because a
close far under the band puts that stop above the fill. Size is a fixed
0.05 BTC, one position at a time, with an 8-bar cooldown after a losing close
so one bad dip cannot retrigger the entry repeatedly.

## Why the trend filter is there

The first version had no EMA filter, a middle-band target and a 1.2 ATR stop.
Over Sep–Nov 2025 (BTC fell from ~108k to ~90k) it took 15 trades and lost
473.93 USDT — it kept buying capitulation bars in a downtrend. Adding the
regime filter cut that window to 3 trades. The shipped parameters (upper-band
target, 2 ATR stop) came from that failure analysis, not from a parameter
sweep: a 1.2 ATR stop on 15-minute bars sits inside normal noise, and a
middle-band target does not cover a 0.1% taker fee on each side.

## Result (Jan–Nov 2025, real Binance spot klines)

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, 32,064 bars of
15 minutes, starting balances 100,000 USDT + 2 BTC, SIM cash account,
maker/taker fee 0.001 (from `instrument.json`):

| Figure | Value |
| --- | --- |
| Orders / positions (closed) | 18 / 6 (6) |
| Winners / losers | 3 / 3 |
| Ending USDT | 100,091.7972035 |
| Realized PnL | +91.7972035 USDT (+0.09%) |
| Fees paid | 64.9482965 USDT |
| Max drawdown | 132.612756 USDT (0.13%) |
| Profit factor | 1.82 |

`result.json` is the engine's own output for this run; check the figures
against it. Honest caveats: **six trades is a small sample** and proves
nothing about an edge. Sensitivity checks I ran and did not ship: loosening
the RSI cap to 35 / 38 / 42 (12 / 15 / 18 trades) gave −10.41 / −42.01 /
−101.48 USDT — the stricter capitulation definition is the idea, and diluting
it made things worse, which is at least consistent. Gross of fees the shipped
version made about +157 USDT; fees ate roughly 40% of it, so this entry as
specified is not viable at 0.1% taker fees without a maker entry or a larger
target. I am submitting it as a documented, reproducible experiment, not as a
profitable system.

## Reproduce

From the repository root:

```sh
# 1. Fetch and verify the data (Binance public archive, Jan-Nov 2025).
#    Writes examples/community/chy-onchain-washed-out-bounce/btcusdt-15m-2025.csv
bash examples/community/chy-onchain-washed-out-bounce/prepare-data.sh

# 2. Build a catalog with the SIM instrument definition shipped here
#    (price/size precision and 0.001 maker/taker fees).
dotnet run --project src/Bytex.Cli -c Release -- catalog add-instrument \
  --path examples/community/chy-onchain-washed-out-bounce/catalog \
  --file examples/community/chy-onchain-washed-out-bounce/instrument.json
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv \
  --path examples/community/chy-onchain-washed-out-bounce/catalog \
  --file examples/community/chy-onchain-washed-out-bounce/btcusdt-15m-2025.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_ms

# 3. Validate the document against that catalog (expect: valid, 0 warnings).
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/chy-onchain-washed-out-bounce/strategy.json \
  --catalog examples/community/chy-onchain-washed-out-bounce/catalog

# 4. Run it. The report lands in
#    examples/community/chy-onchain-washed-out-bounce/reports/chy-onchain-washed-out-bounce/
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/chy-onchain-washed-out-bounce/backtest.json
```

Notes for whoever reruns this: Binance switched kline timestamps from
milliseconds to microseconds during 2025, so `prepare-data.sh` normalises
them by magnitude before the `unix_ms` import — importing the raw archive CSV
would silently place half the year in the wrong millennium. The generated
`catalog/`, `reports/` and `data/` directories and the CSV are local
artifacts, not part of the submission. AI assistance was used to write this
strategy and README; every number above is from an actual engine run on
24 Dec 2026 and rerunning the commands reproduces them.
