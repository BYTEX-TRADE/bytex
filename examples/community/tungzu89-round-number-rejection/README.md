# Round number rejection fade

A mean-reversion entry around psychological round-number levels. The idea is
to fade a failed push through a round level rather than chase a breakout:
when price is just above a round number (step 1,000 USDT by default) and the
bar prints a bullish pin bar — a long lower wick rejecting the level — the
strategy buys the rejection, but only while the market is not in a hard
downtrend and not during the US session open, when round levels are most
likely to be run through rather than respected.

## Market and timeframe

- Instrument: `bx-market:v2/KUCOIN/BTC-USDT` (KuCoin spot, retarget the
  single instrument ref to run it on another market; the round step is a
  parameter).
- Candles: 15-minute bars (`step: 15, aggregation: minute`), evaluated on
  bar close. The 16-bar time stop is 4 hours.

## Entry conditions (all must hold)

1. Bullish pin bar: `cond.pattern.pinBar` with `wickRatio 0.6`,
   `bodyMax 0.35`.
2. Close is above the nearest round level below price (`level.round`,
   `roundStep` parameter, default 1,000) and within `nearPct` (default
   0.4%) of it, measured with `ind.distance` in percent.
3. Trend gate: the 10-bar percent slope of EMA(50) (`ind.slope`) is above
   `slopeFloor` (default −0.05% per bar) — no fading into a falling market.
4. Time gate: bar time inside 00:00–13:00 UTC (`cond.time.window`), i.e.
   outside the US session open.
5. Risk gates: 8-bar cooldown after a losing close (`risk.cooldown`),
   1% daily realised-loss limit (`risk.dailyLoss`, percent of balance),
   at most 1 open position (`risk.maxPositions`).

## Exit and risk rules

- Market buy, `onlyWhenFlat`, sized by `riskPercent` (`riskPct`, default
  0.5% of balance risked to the stop) with a `maxPercentOfBalance` ceiling
  of 20%.
- Stop (`risk.exit`): under the round level, offset by `bufferAtr`
  (default 0.5 × ATR(14)).
- Target: 1.5R. Trail: stop moves to breakeven after +1R.
- Time stop: 16 bars (4 hours).

## Reproduce the reported figures

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Data: real KuCoin public spot candles, BTC-USDT 15-minute, 8,640 bars,
2026-09-15T00:00Z → 2026-12-13T23:45Z, no gaps. Fetched without an API key
from `GET https://api.kucoin.com/api/v1/market/candles`; `fetch_data.py` in
this directory downloads exactly that window. The CSV used for the reported
run has SHA-256
`2da64ca7d100dc9a094d694e2fd224024972b902c8b9e2aa5605de466674c459`
(columns `timestamp,open,high,low,close,volume`, timestamp in unix ms).

```sh
python3 examples/community/tungzu89-round-number-rejection/fetch_data.py ./kucoin-btc-usdt-15m.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog-real --venue KUCOIN --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-real --file ./kucoin-btc-usdt-15m.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/BTC-USDT \
  --candle-series bx-candle:v2/KUCOIN/BTC-USDT/minute/15/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tungzu89-round-number-rejection/strategy.json \
  --catalog ./catalog-real
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tungzu89-round-number-rejection/backtest.json \
  --output ./reports
```

`backtest.json` starts a KUCOIN cash account with 100,000 USDT, no parameter
overrides, engine default fill model, and the instrument's own fee schedule
from the fetched KuCoin definition (0.10% maker / 0.10% taker). The submitted
`result.json` is the engine output of exactly that run; rerunning it
reproduced every figure below exactly (orders, positions, ending balance,
PnL, drawdown — only the elapsed-time fields differ).

## Reported result (real data)

8,640 fifteen-minute bars, 2026-09-15T00:00Z → 2026-12-13T23:45Z. Over the
same window BTC fell from 78,196.60 to 47,606.10 USDT (buy-and-hold −39.1%):

- Orders: 224; positions: 72 (all closed); fills: 146 rows in `fills.csv`.
- USDT: start 100,000.00 → end 95,958.58; total PnL −4,041.42 USDT
  (−4.04%, all realised); fees 2,824.93 USDT.
- Max drawdown: 4,061.21 USDT (4.06%). Win rate 22.2% (16/72),
  profit factor 0.18, expectancy −56.13 USDT per position.

Reported as-is: the strategy loses on this window, and about 70% of the
loss is fees — pin-bar rejections near round levels fire often (72 trades in
90 days) and the 1.5R target does not cover round-trip costs at this
frequency in a falling market. The risk gates do keep the drawdown to 4.06%
while the market fell 39%, but that is capital preservation, not an edge.
The obvious knobs for a follow-up study are a stricter `nearPct` selectivity
filter, a higher timeframe, or a wider target; none of those were tuned
against this window, so the figures above are out-of-sample with respect to
the parameters.

An earlier wiring check on the engine's synthetic sample catalog
(`write-sample-catalog ./catalog 20000`, seed 7, SIM/BTCUSDT 1-minute)
also lost (−1.68%, fees 2,862.07 USDT over 72 positions), which is what
motivated reporting the real-data run instead of a synthetic one.
