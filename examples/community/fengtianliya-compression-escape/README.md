# Compression Escape

## Idea

Compression Escape looks for an upside breakout after a persistently narrow
24-hour range. It trades only when the breakout closes above the 100-period EMA
and RSI indicates positive momentum. The hypothesis is that a sustained quiet
range can precede a directional move; the filters seek alignment with that move.

## Market and timeframe

- Market: Binance BTC/USDT spot (`bx-market:v2/BINANCE/BTCUSDT`)
- Candle: one hour, last price, provider source
  (`bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider`)
- Direction: long only, one position at a time

## Entry

On a bar close:

1. Calculate the high and low of the previous 24 bars, excluding the current bar.
2. Require the range width, measured as the percentage distance from the low
   to the high, to be below 4% for six consecutive bars.
3. Require the close to cross above the prior-range high.
4. Require the close to be above the 100-period EMA and the 14-period RSI
   to be above 55.
5. Submit a market buy only when flat.

The range is recalculated each bar. The six-bar condition is evaluated together
with the breakout condition, including on the breakout bar.

## Exit and sizing

- Stop: prior-range low, with a 0.5 ATR(14) buffer below it.
- Target: 2R.
- Move the stop to breakeven after 1R.
- Close after 48 bars if no other exit has occurred.
- Size the position using 0.5% risk per trade (`riskPercent` sizing, so the
  quantity is set by the distance from entry to the stop level).

R is the initial per-unit risk from entry to stop. Market-order slippage, gaps,
fees and exchange constraints can cause realized risk to differ from the
configured amount.

## Backtest result (reported honestly: net negative)

The original, untuned strategy lost 5.58% net over January 2024–November
2026; approximately 5,224 USDT in gross profit was outweighed by 10,807 USDT
in fees. Sensitivity tests did not establish reliable profitability: the 2%
compression threshold lost 0.89% with a 3.77% drawdown over 90 positions,
while the best observed profit factor of about 1.02 is consistent with noise.

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
run 2026-12-24. `result.json` is the Engine's unmodified JSON output for
`backtest.json`; a rerun reproduced every figure below exactly.

| Figure | Value |
| --- | --- |
| Period (UTC) | 2024-01-01 00:59:59 → 2026-11-30 23:59:59 (25,560 hourly bars) |
| Starting balance | 100,000 USDT |
| Ending balance | 94,416.79 USDT |
| Net PnL | −5,583.21 USDT (−5.58%) |
| Fees paid | 10,807.06 USDT |
| Orders / positions | 765 orders, 219 positions (219 closed, 0 open) |
| Win rate | 43.4% (95 winners, 124 losers) |
| Average winner / loser | +525.87 / −447.91 USDT |
| Max drawdown | 9,219.81 USDT (8.91%) |
| Sharpe / Sortino | −0.29 / −0.43 |
| Profit factor | 0.90 |
| Expectancy | −25.49 USDT per position |
| Average holding time | about 35 hours |

What this shows: before fees the entries made about +5,224 USDT, but 219
round trips at Binance spot taker/maker fees of 0.1% cost 10,807 USDT, so the
strategy as configured loses money net of fees on this window. The stop sits
below the whole prior range, which makes positions large relative to the
0.5% risk budget and fees correspondingly heavy. A one-parameter-at-a-time
sensitivity check (not used to retune the submitted defaults) found that
tightening the compression threshold to 2% cuts the loss to −0.89% with a
3.77% max drawdown over 90 positions, but no variant tested was convincingly
profitable after fees; the best profit factors were about 1.02, which is
noise-level. The submitted parameters are the original design, not fitted to
this data.

## Data

- Source: Binance public archive, monthly spot klines
  `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-YYYY-MM.zip`
  for 2024-01 through 2026-11 (35 files, 25,560 bars, no gaps reported by
  `catalog check`).
- SHA-256 of the concatenated per-file checksum list used for the run:
  `d96ae67676da105b282e0b337a691c12fc481487caa80284d9cf39b0ad42071f`.
- Instrument definition (tick 0.01, step 0.00001, min notional 5 USDT,
  maker/taker fee 0.001) fetched with the Engine's own catalog command from
  Binance's public data mirror (no API key):
  `bytex catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT --base-url https://data-api.binance.vision`
  (the default `api.binance.com` host returns 451 from the author's region).
- Bars are stamped with the Binance close time (column 6), matching how the
  Engine's Binance adapter stamps klines. 2024 files use millisecond
  timestamps, 2025+ files microsecond timestamps.
- Fee/fill assumptions: the instrument's 0.1% maker/taker fees, simulated
  venue fills from hourly bars only (no intra-bar path beyond the bar's own
  high/low, no order-book depth, no slippage beyond the Engine's simulated
  fills). Starting balance 100,000 USDT, no parameter overrides.

## Reproduction

From the repository root, with this directory copied to
`examples/community/fengtianliya-compression-escape/`:

```sh
# 1. instrument definition (public data, no API key)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path examples/community/fengtianliya-compression-escape/catalog \
  --venue BINANCE --quote USDT --base-url https://data-api.binance.vision

# 2. download and import the monthly 1h klines, 2024-01 .. 2026-11
#    (2024 files: --timestamp-format unix_ms; 2025+ files: unix_us)
for f in BTCUSDT-1h-*.csv; do
  dotnet run --project src/Bytex.Cli -- catalog import-csv \
    --path examples/community/fengtianliya-compression-escape/catalog \
    --file "$f" --kind bars \
    --instrument bx-market:v2/BINANCE/BTCUSDT \
    --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider \
    --timestamp-format unix_us --no-header \
    --columns timestamp=6,open=1,high=2,low=3,close=4,volume=5
done

# 3. validate and run (paths in backtest.json are relative to this directory,
#    so run the backtest from inside it)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/fengtianliya-compression-escape/strategy.json \
  --catalog examples/community/fengtianliya-compression-escape/catalog
cd examples/community/fengtianliya-compression-escape
dotnet run --project ../../../src/Bytex.Cli -- backtest \
  --config ./backtest.json --output ./reports
# writes reports/compression-escape-backtest/result.json
```

Validation on the author's run: `Compression Escape: valid (0 warnings)`,
both with and without `--catalog`.

## AI disclosure

This strategy document, README and PR description were drafted with AI
assistance (Codex), then validated and backtested by the author before
submission, per the hackathon rules allowing AI tools. Every figure above
comes from the actual Engine run in `result.json`.
