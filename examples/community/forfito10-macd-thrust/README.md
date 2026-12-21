# MACD thrust with trend and strength filters

A long-only trend-momentum strategy for BTCUSDT on hourly bars. It buys only
when momentum turns up inside an established uptrend, and it stands aside in
chop: the two filters are the strategy, the MACD cross is just the trigger.

## Idea

A MACD signal-line cross on its own fires constantly in sideways markets and
the fees eat the account. This document requires three things at once:

- **Thrust:** the MACD line (12/26/9) crosses above its signal line — the
  histogram turns positive.
- **Trend:** EMA(20) is above EMA(50), so the cross happens inside an uptrend,
  not against one.
- **Strength:** ADX(14) is above 25, so the market is actually trending.

## Rules

- **Entry:** market buy when all three conditions hold, only while flat, and
  not within 12 bars after a losing position closed (cooldown).
- **Sizing:** 25% of balance per position, one position at a time.
- **Stop:** 2.5 × ATR(14) below the fill.
- **Target:** 2.5R (2.5 × the entry-to-stop distance).
- **Trail:** after 1R of profit the stop moves to breakeven and never loosens.
- **Time stop:** close after 120 bars (5 days) if neither stop nor target hit.

Parameters (`adxMin`, `stopAtr`, `targetR`, `sizePct`) are document
parameters, so a sweep can vary them without editing the graph.

## Backtest

Real Binance spot BTCUSDT hourly klines, 2023-01-01 to 2025-12-31
(26,303 bars), from the Binance public archive
(`data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`). The 36 monthly
zip files are identified by SHA-256 in `data-checksums.txt`; the data itself
is not redistributed. One archive candle is missing at the source: the
2023-03 file has 743 rows, not 744 — there is no 2023-03-24 13:00 UTC bar
(the series jumps 12:00 → 14:00). 26,304 hourly slots minus that one gap is
the 26,303 bars imported; nothing was interpolated. Starting balance
100,000 USDT, venue fees 0.1% maker/taker from the instrument definition.

Execution model: this is a bar-driven backtest, so intrabar order is an
assumption, not data. The engine's default `BarExecutionMode.OhlcPath`
presents each bar as open → nearer extreme → farther extreme → close, and
resting stop/target orders match along that path before the strategy reacts
to the bar. A bar whose stop and target both lie inside its range therefore
resolves in path order; the engine offers `HighFirst`/`LowFirst` modes to
bound that assumption, which this run does not vary.

Engine commit `1aa9c57` (Release BYTEX Engine 1.0.1), .NET SDK 10.0.405,
Linux x86_64. Result (`result.json`, run `macd-thrust-btcusdt-1h`):

| Metric | Value |
|---|---|
| Orders / positions | 241 / 79 (all closed) |
| Win rate | 39.2% (31 winners, 48 losers) |
| Ending balance | 110,264.73 USDT (+10.26%) |
| Fees | 4,212.73 USDT |
| Max drawdown | 4,848.19 USDT (4.40%) |
| Profit factor | 1.54 |
| Sharpe / Sortino | 0.79 / 1.51 |
| Expectancy | +129.93 USDT per position |

## Ablation: which filter earns its keep?

A 2×2 ablation over the two headline parameters, everything else locked at
the shipped values (`targetR` 2.5, `sizePct` 25, same data, fees and
window). Each cell is a full engine run; `ablation.py` in this directory
generates the four document/config variants and prints the table from their
`result.json` files.

| adxMin | stopAtr | PnL % | Positions | Win % | Profit factor | Max DD % |
|---|---|---|---|---|---|---|
| 20 | 1.5 | −7.08 | 153 | 22.9 | 0.74 | 9.46 |
| 20 | 2.5 | +6.85 | 131 | 32.8 | 1.21 | 5.80 |
| 25 | 1.5 | −6.12 | 89 | 21.3 | 0.63 | 8.06 |
| **25** | **2.5** | **+10.26** | **79** | **39.2** | **1.54** | **4.40** |

Reading it honestly: the stop width is the dominant factor (widening
1.5 → 2.5 ATR adds roughly +14 to +16 points at either ADX level), and the
ADX filter's contribution at the wide stop is smaller (+3.4 points) but
comes with far fewer, better positions (131 → 79) and a lower drawdown.
Neither filter alone is profitable at the tight stop. The shipped cell
reproduces the headline result exactly, as it should — it is the same run.

This is an in-sample sensitivity analysis, not evidence of robustness: the
same three years were used to choose and to evaluate these parameters, so
the table shows how the result moves, not that it would survive unseen
data. No parameters were re-optimized for this table.

## Parameter neighbourhood (honest sweep)

The wider neighbourhood around the shipped defaults, same data and window,
varying `adxMin` / `stopAtr` / `targetR`:

| adxMin | stopAtr | targetR | PnL % | Win % |
|---|---|---|---|---|
| 20 | 1.5 | 2.5 | −7.08 | 22.9 |
| 25 | 1.5 | 2.5 | −6.12 | — |
| 22 | 2.0 | 2.5 | −2.40 | 21.9 |
| 25 | 2.0 | 2.0 | +2.87 | 34.5 |
| 25 | 2.0 | 2.5 | +2.47 | 25.9 |
| 30 | 2.0 | 2.5 | +5.02 | 32.2 |
| **25** | **2.5** | **2.5** | **+10.26** | **39.2** |
| 25 | 2.5 | 2.0 | +6.33 | 40.5 |
| 25 | 2.5 | 3.0 | +15.43 | 38.5 |
| 25 | 3.0 | 2.5 | +12.60 | 39.0 |
| 30 | 2.5 | 2.5 | +11.59 | 44.6 |

The strategy only works with the strength filter on and a stop wide enough
(≥2 ATR) to survive hourly noise; below that, churn and fees dominate. The
shipped defaults sit inside that positive region rather than on its edge,
but this remains sensitivity around an in-sample choice, not a robustness
proof. Past performance on one symbol and window is not a claim about live
trading.

## How this differs from the other MACD community entry

PR #2822 (`jiuninnai-macd-trend-rsi-band`) also buys a MACD turn in an
uptrend, so the overlap is worth stating plainly. The entries differ in the
filter that does the work: #2822 requires price above EMA(100) with RSI(14)
inside a 50–60 band, sizes at 1% risk capped to 25% notional, targets 2R
with a 168-bar time stop, and evidences itself on 20,000 deterministic
synthetic bars (+2.98%). This document instead gates on trend *strength*
(ADX(14) > 25) plus EMA(20) > EMA(50), sizes a flat 25% of balance, targets
2.5R with a 120-bar time stop and a 12-bar post-loss cooldown, and is
evidenced on three years of real Binance hourly data. The ablation above is
the claim to judge: it isolates what the ADX gate and the stop width each
contribute, which a single headline PnL cannot.

## Reproduce

From the repository root:

```sh
# 1. Download the 36 monthly archives (2023-01 .. 2025-12)
for y in 2023 2024 2025; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  curl -O https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$y-$m.zip
done; done
sha256sum BTCUSDT-1h-*.zip   # compare with data-checksums.txt

# 2. Merge into one CSV: timestamp(ms),open,high,low,close,volume
#    (newer archives use microsecond timestamps; divide those by 1000)

# 3. Build the catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv \
  --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 4. Validate and run
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/forfito10-macd-thrust/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/forfito10-macd-thrust/backtest.json --output ./reports
```

`btcusdt-instrument.json` is the standard CurrencyPair definition for
BINANCE/BTCUSDT (price precision 2, size precision 5, 0.1% maker/taker
fees). `fetch-instruments` can generate it where Binance is reachable; the
author's sandbox got HTTP 451 from Binance, hence the manual file.

The run writes `reports/macd-thrust-btcusdt-1h/result.json`; the figures
above are that file's. Rerunning reproduces them exactly (the engine is
deterministic).

To reproduce the ablation table instead:

```sh
python3 examples/community/forfito10-macd-thrust/ablation.py
```

It writes the four parameter variants and their reports under
`ablation-runs/` and prints the table from the four `result.json` files.

AI disclosure: AI tools were used to draft the document and this README;
validation, catalog build and backtest were run for real, and every number
above is engine output checked against the run logs.
