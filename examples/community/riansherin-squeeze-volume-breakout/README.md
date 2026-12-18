# Squeeze volume breakout

Long-only BTCUSDT spot strategy on 4-hour bars, as a version 2 strategy
document (`strategy.json`). The idea: a breakout is more likely to follow
through when it starts from a volatility squeeze — price has been quiet
relative to its own recent history — and when the breakout bar trades with
abnormally high volume. Compression is measured against the instrument's own
history (a z-score), not a fixed width threshold, so the same rule adapts as
BTC's volatility regime changes.

## Market and input

- Instrument: `bx-market:v2/BINANCE/BTCUSDT` (Binance spot, long only, cash).
- Input: 4-hour provider bars (`hour/4`), evaluated on the bar close.

## Entry conditions (all must hold on the same bar close)

1. **Compression:** the z-score of Bollinger width (20 bars, 2 sigma; width =
   (upper − lower) / middle, bands over typical price as the engine computes
   them) over the last 100 bars is below −0.5, and has been below −0.5 for
   6 consecutive bars including the current one.
2. **Breakout:** the close crosses above the Bollinger upper band on this bar
   (previous close at or below the previous upper band).
3. **Volume confirmation:** the z-score of bar volume over the last 20 bars
   is above 1.0 — the breakout bar traded at least one standard deviation
   more volume than its recent average.
4. **Trend filter:** the close is above the 100-bar EMA, so breakouts are
   only taken in the direction of the prevailing trend.
5. **Cooldown:** at least 6 bars have passed since a losing position closed.

## Exit and risk rules

- **Stop:** 2 × ATR(14) below the signal bar's close (the level is computed
  in the graph and wired to both the order's sizing stop and the exit node).
- **Target:** 3R (three times the entry-to-stop distance).
- **Trail:** after the position is 1.5R in profit, the stop trails 2 × ATR
  behind the bar close and never loosens.
- **Time stop:** the position is closed after 42 bars (7 days) if neither
  stop nor target was reached — a squeeze breakout that has not moved in a
  week is treated as failed.
- **Sizing:** risk 1% of the balance to the stop (`riskPercent`), with the
  position notional capped at 25% of the balance. One position at a time
  (`onlyWhenFlat`, entry/manage phases).

All thresholds above are document parameters with defaults; `backtest.json`
runs the defaults with no overrides.

## Data

Real public Binance spot BTCUSDT 4h klines, 2023-01-01T00:00:00Z to
2026-12-18T04:00:00Z (8,684 closed bars), fetched without any account or API
key from the public market-data endpoint
`https://data-api.binance.vision/api/v3/klines` (the same public data as
`api.binance.com`, which is geo-restricted from some regions). The catalog
CSV the mirror script writes from that fetch has SHA-256
`5e721feffd6a9bbc3579a2170c369985486f33447183f0a11b5c6866a7251806`
(columns `timestamp,open,high,low,close,volume`, timestamp = bar open in
unix milliseconds). The data file itself is not committed; the fetch command
below regenerates it. Note the window end moves as new bars close, so a
later fetch contains more bars and a different checksum; the figures below
are for the window and checksum stated here.

## Reproduce

From the repository root:

```sh
# 1. Fetch the bars and write the catalog CSV (also reruns the mirror below)
python3 examples/community/riansherin-squeeze-volume-breakout/mirror_backtest.py \
  --write-csv btcusdt-4h.csv

# 2. Build the catalog: instrument definition + bars
#    (geo-blocked region? add the BTCUSDT spot definition instead with
#     catalog add-instrument --path ./catalog --file btcusdt.json)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 3. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/riansherin-squeeze-volume-breakout/strategy.json \
  --catalog ./catalog

# 4. Run the backtest; the engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/riansherin-squeeze-volume-breakout/backtest.json \
  --output ./reports
```

Run configuration (`backtest.json`): simulated BINANCE cash venue, starting
balance 10,000 USDT, fees 0.1% of notional per fill (`feeModel: percent`,
rate 0.001), OHLC-path bar execution, whole fills, no slippage probability,
fill-model seed 7, document defaults (no parameter overrides).

## Results

### Engine result

`result.json` in this directory is the engine's own output, generated
2026-12-18 with the commands above against engine commit
`a0e400c3438e29dd0839bca6b081491c097606b2` (.NET SDK 10.0.405, as
`global.json` requires). `documents validate` passed first: valid,
0 warnings. One local substitution: `catalog fetch-instruments` was
geo-blocked from the authoring region (Binance HTTP 451), so the
BTCUSDT spot instrument definition was added with
`catalog add-instrument` from a JSON file matching Binance spot
parameters (price increment 0.01, size increment 0.00001, 0.1% fees);
the bars themselves are the real fetched klines described above
(8,684 bars imported). In an unrestricted region step 2 as written
produces the same catalog.

| Figure (USDT unless stated) | Engine result |
|---|---|
| Period | 2023-01-01 to 2026-12-18 (8,684 × 4h bars) |
| Starting balance | 10,000.00 |
| Final account value | 10,751.75 |
| Net PnL | +751.75 (+7.52%) |
| Positions | 44 closed, 0 open (88 fills, 135 orders) |
| Win rate | 47.7% (21 winners, 23 losers) |
| Profit factor | 1.50 |
| Maximum drawdown | 522.04 (4.84%) |
| Total commissions | 230.88 |
| Sharpe / Sortino | 0.49 / 0.84 |

The engine figures are close to the mirror below (+6.45%) but not
identical, as expected: the engine fills market orders on the signal
bar and walks the OHLC path, while the mirror fills at the next bar's
open and checks the stop before the target. Same honest reading: a
low-exposure rule, mostly in cash, capturing a small part of a
strongly rising market with drawdown under 5%.

### Mirror backtest (Python, not the engine)

`mirror_backtest.py` re-implements the same rules in plain Python over the
same bars, using the engine's indicator definitions (Bollinger over typical
price with population stdev, z-scores including the current bar, EMA seeded
with the first close, Wilder ATR). It is deliberately conservative where a
bar-level mirror must choose: signals fill at the **next bar's open**, the
stop is checked before the target inside a bar, a gap through the stop fills
at the open, and fees are 0.1% per side. Engine figures will differ (the
engine fills market orders on the signal bar and walks the OHLC path); the
mirror exists so the rules have honest, checkable numbers before the engine
run. Full output, including every trade, is in `mirror-result.json`.

| Figure (USDT unless stated) | Mirror result |
|---|---|
| Period | 2023-01-01 to 2026-12-18 (8,684 × 4h bars) |
| Starting equity | 10,000.00 |
| Final equity | 10,645.05 |
| Net PnL | +645.05 (+6.45%) |
| Trades | 47 |
| Win rate | 44.7% |
| Profit factor | 1.415 |
| Maximum drawdown | 508.47 (4.8% of peak equity) |
| Total fees paid | 243.14 |
| Exits | 33 stop, 12 target, 2 time-stop |
| Buy-and-hold over same window | +171.16% |

Read honestly: this is a low-exposure breakout rule that sat in cash most of
the window, so it captured only a small part of a strongly rising market
while keeping drawdown under 5%. The parameters are round, principled
defaults chosen before running (not fitted to this window); treat the result
as evidence the rules execute and roughly break even after fees, not as a
performance claim.

## AI disclosure

This entry was drafted with AI assistance (strategy design, document,
mirror backtest and this README), as the hackathon rules allow, and the
mirror backtest was actually run on the real data described above. The
engine `result.json` will likewise come from an actual engine run, not from
the mirror.

### Robustness (mirror, reported not re-tuned)

`robustness.py` / `robustness.json` rerun the mirror with one parameter
changed at a time around the defaults, plus a per-entry-year breakdown.
Defaults were round values chosen before running and were **not** changed
after seeing these numbers.

- By entry year (PnL USDT): 2023 +198.91 (12 trades), 2024 +205.62 (15),
  2025 −43.81 (12), 2026 +284.32 (8). Three of four years positive; the
  losing year is small.
- Neighbourhood: 13 of 18 one-at-a-time variants stay profitable
  (net +1.67% to +17.09%). The two losing corners are a much stricter
  squeeze gate (z < −0.8: −0.75%, only 27 trades) and a tighter stop
  (1.5 ATR: −1.20%). Read honestly: the edge is modest and parameter
  choice matters; this is not a knife-edge single point, but it is also
  not robust to every change.
