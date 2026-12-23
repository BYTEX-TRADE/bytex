# Round-number second-touch continuation (BTCUSDT 1h)

Long-only strategy document (JSON v2) for the community strategy track.

## Idea

Major round numbers (multiples of 5,000 USDT on BTC) act as liquidity magnets.
This strategy does not buy the first break of a round level and does not fade
the first retest. It counts distinct touches of the round level below price —
a touch is a 1h close within 0.15% above the level, and touches only count
again after price has left that band. The first touch is ignored; entry
happens on the **second** distinct touch, and only while the EMA(50) slope
over 5 bars is positive, i.e. the level is being accepted as support in a
rising market rather than merely spiked through.

This is deliberately not a channel breakout (Donchian/Keltner/range), not band
mean-reversion (z-score/VWAP/regression) and not an EMA cross: the entry
trigger is touch-counting behaviour at a psychological level, implemented with
`level.round` + `ind.distance` + `flow.counter`.

## Rules

- Market/timeframe: BTCUSDT spot, 1h bars, long only, one position at a time.
- Entry: second distinct touch (close within 0.15% above a 5,000-step round
  number) with EMA(50) 5-bar slope > 0; market buy at that close. The touch
  counter resets when a position closes and the strategy returns to the
  counting phase.
- Stop: 0.6% below the round level.
- Target: 2R. Trail: stop moves to breakeven after +1R.
- Time stop: 96 bars. Cooldown: 24 bars after a losing close.
- Sizing: risk 1% of balance per trade (`riskPercent`), capped at 25% of
  balance notional (`maxPercentOfBalance`).

Known simplifications versus a hand-coded version: the document graph cannot
pin the exact level that was first crossed (the round level is recomputed
from the current close), and there is no "armed only after 48 bars below the
level" or invalidation rule. What is submitted is exactly what the graph
does, and the backtest below is that graph's own output.

## Data

Binance public archive spot klines, BTCUSDT 1h, monthly files
2024-01 … 2025-12 (17,544 bars, no gaps), from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`.
SHA-256 of the 24 monthly zips as published by Binance are in
`data-checksums.txt`; every zip was verified against its `.CHECKSUM` file.
The converted CSV used for the import (columns
`timestamp,open,high,low,close,volume`, unix ms) has SHA-256
`c54c5a203b91848e026d96f5ce5f71de7e056d9272249e38cfe078016706ab41`.
Data itself is not redistributed in this PR. Instrument definition used for
the catalog is the sample BTCUSDT spot definition (price increment 0.01,
size increment 0.000001, maker/taker fee 0.1%) with the market key
`bx-market:v2/BINANCE/BTCUSDT`.

## Reproduce

Engine commit `a0e400c`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.
From the repository root:

```sh
# 1. download + verify the 24 monthly archives (2024-01..2025-12)
for y in 2024 2025; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  f=BTCUSDT-1h-$y-$m.zip
  curl -O https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/$f
  curl -O https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/$f.CHECKSUM
done; done
sha256sum -c *.CHECKSUM
# 2. convert to one CSV: timestamp(unix ms),open,high,low,close,volume
#    (archive timestamps after 2024 are microseconds; divide those by 1000)
# 3. build the catalog (instrument JSON: sample BTCUSDT spot definition with
#    id bx-market:v2/BINANCE/BTCUSDT)
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog-real --file btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-real \
  --file btcusdt-1h-2024-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
# 4. validate + backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ardimakefun-round-number-second-touch/strategy.json \
  --catalog ./catalog-real
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ardimakefun-round-number-second-touch/backtest.json \
  --output ./reports
```

## Result (engine output, `result.json`)

Validation: **valid, 0 warnings** (with and without `--catalog`).

Backtest 2024-01-01 → 2025-12-31, 17,544 bars, 100,000 USDT cash account,
fees from the instrument definition (0.1% maker/taker):

- Orders: 243; positions: 81 closed, 0 open
- Win rate: 28.4% (23 winners, 58 losers); average duration 06:44:26
- Ending balance: **95,180.36 USDT** (PnL **-4,819.64 USDT, -4.82%**)
- Commissions: 3,935.50 USDT
- Max drawdown: 5,158.21 USDT (5.15%); profit factor 0.57; expectancy -59.50 USDT

This is a losing strategy on this window and is reported as such. Fees are
most of the loss: the gross edge of second-touch entries at this band/step
does not cover 0.1% taker fees at 81 trades. A parameter neighbourhood check
(step 1,000–10,000, band 0.1–0.3%) was also negative throughout, so the
submitted parameters are the original design values, not a tuned optimum.
Rerunning the backtest reproduces every figure above exactly (only the
run timestamps/elapsed time in `result.json` differ).

AI disclosure: an AI assistant helped design the strategy, write the document
and this README, and ran the validation/backtest for real; the numbers are
the engine's own output. Backtest and public data only — no exchange keys,
no live trading, no deposit.

Participant: ardimakefun
