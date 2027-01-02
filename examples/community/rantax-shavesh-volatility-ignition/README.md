# Volatility ignition

A long-only SOLUSDT strategy on 4-hour bars. It buys the bar that starts a volatility
regime: a 4-hour close that moves at least 1.5 ATR from the previous close and finishes in
the top 40% of its own range, while price is above the 200-bar EMA. The position is held
while the swing holds (close above the 50-bar EMA), protected by a 2 ATR stop, and closed
after 48 bars at the latest.

- Market: SOLUSDT spot, SIM venue (Binance spot data)
- Timeframe: 4-hour bars
- Engine: Bytex v1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Entry directory: `examples/community/rantax-shavesh-volatility-ignition/`

## Read this first

The +70.31% is not a broad edge, and this README does not pretend it is. The 25 exits that
survive to the 48-bar time stop are all winners and carry +119,794.51 USDT; the other 70
exits net -49,482.55 USDT. The top five trades are 59.7% of the net, the median trade is
-546.19 USDT, and the most recent window (2025-2026) is +1,010.36 USDT at profit factor
1.07 with a 9.68% drawdown - essentially flat. The edge is a plausible, honestly measured
swing idea selected in-sample, not a proven one.

## Idea

Volatility is not constant. It clusters: long quiet stretches, then a bar that is far
larger than the recent average. That bar is a regime event - new information arrived and
everyone had to reprice at once. When the bar also closes near its high, the repricing
went one way, and the drift after such a bar tends to continue for hours to days rather
than reverse immediately.

The strategy measures the event in ATR units, not percent, so the same threshold means the
same thing in a quiet 2023 and a violent 2021:

```
move      = close - previous close
expansion = move > 1.5 x ATR(14)
strong    = close > low + 0.6 x (high - low)
trend     = close > EMA(200)
entry     = expansion and strong and trend
```

The EMA(200) condition is the second regime: ignition is only bought with the long-term
tide, because a wide up bar under a falling 200-bar mean is more often a bear-market
bounce than a new leg. The trade is a swing, not a trend ride: it ends when price loses the
50-bar EMA, at the stop, or after 48 bars.

The edge is short-horizon drift after a volatility shock, and it is deliberately harvested
with a short holding period and a hard stop rather than by staying long. On the full
sample the average holding time is 4.1 days and the strategy is in the market about 17% of
the calendar time.

## Rules

| Step | Rule in the document |
| --- | --- |
| Trigger | `close - previous close > 1.5 x ATR(14)` (`level.prevBar` + `ind.math`, `ind.atr`) |
| Confirmation | `close` in the top 40% of the bar's range |
| Regime | `close > EMA(200)` |
| Entry | market buy, next evaluation of the same close, one position |
| Initial stop | `close - 2 x ATR(14)` from the signal bar, wired to both the sizing estimate and `risk.exit` |
| Exit | `act.close` when `close < EMA(50)`; 2 ATR stop; 48-bar time stop |
| Target | none |
| Position count | `risk.maxPositions` = 1, `onlyWhenFlat` |
| Cooldown | `risk.cooldown` = 12 bars after a losing close |
| Sizing | `riskPercent` 1% of balance, `maxNotional` 25,000 USDT, `maxPercentOfBalance` 25 |

Five parameters are exposed in `strategy.json`: `expansionAtr` (1.5), `riskPct` (1),
`stopAtr` (2), `timeStopBars` (48) and `cooldownBars` (12).

## Risk rules, and what actually binds

| Control | What the run shows |
| --- | --- |
| Risk-based sizing (1%), capped at 25k/25% | The stop estimate sizes each entry. 49 of 95 buys were capped by the 25,000 USDT ceiling first (median estimated notional 24,999.82; minimum 5,024.26), so for those the risk is below 1% of the balance at the estimate. |
| 25,000 USDT / 25% ceilings | The smaller ceiling applies. At 100,000 USDT start the two are equal; the 25k ceiling is the one that binds on 49 entries. 49 executed notionals exceed 25,000 (max 25,317.44) because the default market fill is worse than the sizing reference - the cap is checked before execution. |
| Stop | 35 positions left at the stop, every one filled exactly at its trigger (0 slippage); the stop is cancelled when the position closes another way (60 cancels). The largest single loss was 1,522.92 USDT (1.5% of the starting balance): the stop is placed from the signal close while the fill is above it, so the realised risk can exceed the 1% estimate. |
| One position | 0 overlapping position intervals. |
| 12-bar cooldown | 61 losing closes, 60 followed by another entry, minimum gap exactly 12 bars, 0 violations. |
| Time stop | 25 positions left exactly 48 bars (8 days) after entry. |
| No un-fireable control | No daily-loss limit or exposure node is included: with one position and a cooldown after every loss neither can be the binding constraint, and a control that cannot fire is worse than none. |

## Data

Binance public spot archive, SOLUSDT 4h klines, no key required:

`https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/4h/SOLUSDT-4h-<yyyy-mm>.zip`

76 monthly files, 2020-08 through 2026-11, concatenated in month order. Every zip is checked
against its published `.CHECKSUM` before it is used. Older files carry millisecond
timestamps and newer ones microseconds; the loop below normalises every timestamp to
microseconds, the format the import expects. Rebuilding with this loop reproduces the exact
file used here: **13,817 rows, 2,187,960 bytes, SHA-256
`2458cbd76837ec58b3a760fd81437f85de3cbbaaa00652f3b70c9e2fd36ef5be`**.

```powershell
$months = @(); for ($y = 2020; $y -le 2026; $y++) { for ($m = 1; $m -le 12; $m++) {
  $d = [datetime]"$y-$($m.ToString('00'))-01"
  if ($d -ge [datetime]"2020-08-01" -and $d -le [datetime]"2026-11-01") { $months += "$y-$($m.ToString('00'))" } } }
Remove-Item SOLUSDT-4h-all.csv -ErrorAction SilentlyContinue
foreach ($mo in $months) {
  $name = "SOLUSDT-4h-$mo"
  Invoke-WebRequest "https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/4h/$name.zip" -OutFile "$name.zip"
  Invoke-WebRequest "https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/4h/$name.zip.CHECKSUM" -OutFile "$name.zip.CHECKSUM"
  $expected = (Get-Content "$name.zip.CHECKSUM").Split()[0]
  $actual = (Get-FileHash "$name.zip" -Algorithm SHA256).Hash.ToLower()
  if ($actual -ne $expected) { throw "checksum mismatch: $name" }
  Expand-Archive "$name.zip" -DestinationPath . -Force
  $lines = Get-Content "$name.csv"
  if ($lines[0].Split(',')[0].Length -eq 13) {
    $lines = $lines | ForEach-Object { $p = $_.Split(','); $p[0] = [string]([long]$p[0] * 1000); $p -join ',' }
  }
  $lines | Add-Content SOLUSDT-4h-all.csv
}
```

The catalog uses a SIM instrument for SOLUSDT with 0.1% maker/taker fees:

```json
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/SIM/SOLUSDT",
  "rawSymbol": "SOLUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "SOL",
  "pricePrecision": 2,
  "sizePrecision": 3,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.001",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
```

Save it as `solusdt-instrument.json` next to the catalog, **not** inside the example
directory: `ShippedExampleTests` reads every `*.json` under `examples/` and dispatches by
shape, so an instrument file there is validated as a strategy document and fails the suite.

## Reproduce

Prerequisites: the .NET 10 SDK installed and active (`dotnet --version` reports 10.x), and a
clone of the repository. All commands run from the **repository root**; `catalogPath` and
`payload.documentPath` in `backtest.json` are resolved against the working directory.

```powershell
dotnet build
$bytex = "src/Bytex.Cli/bin/Debug/net10.0/bytex.exe"

# 1. catalog (the directory stays outside examples/)
& $bytex catalog add-instrument --path ./catalog --file ./solusdt-instrument.json
& $bytex catalog import-csv -p ./catalog -f ./SOLUSDT-4h-all.csv -k bars `
    -i bx-market:v2/SIM/SOLUSDT `
    --candle-series bx-candle:v2/SIM/SOLUSDT/hour/4/last/provider `
    --timestamp-format unix_us --no-header `
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 2. validate (the first is the command CI runs)
& $bytex documents validate --document ./examples/community/rantax-shavesh-volatility-ignition/strategy.json
& $bytex documents validate --document ./examples/community/rantax-shavesh-volatility-ignition/strategy.json --catalog ./catalog

# 3. backtest
& $bytex backtest --config ./examples/community/rantax-shavesh-volatility-ignition/backtest.json --output ./reports
```

`result.json` is the engine's JSON result of the run, copied from
`reports/rantax-shavesh-volatility-ignition/result.json`. Rerunning reproduces it exactly
except for `runStarted`, `runFinished` and `elapsedSeconds`.

## Results

All figures are from the submitted `result.json` (100,000 USDT starting balance, 0.1%
maker/taker fees from the instrument, default deterministic fill model, no parameter
overrides, 2020-08-11 04:00 to 2026-11-30 20:00 UTC, 13,817 4-hour bars):

| Figure | Value |
| --- | --- |
| Orders / positions | 250 / 95 (all closed) |
| Win rate | 35.8% (34 winners, 61 losers) |
| Ending balance | 170,311.97 USDT |
| Net PnL | **+70,311.97 USDT (+70.31%)** |
| Fees | 3,993.28 USDT |
| Max drawdown | 10,550.15 USDT (6.74%) |
| Profit factor | 2.27 |
| Sharpe / Sortino | 0.99 / 1.91 |
| Expectancy | 740.13 USDT per trade |
| Average winner / loser | 3,701.44 / -910.44 USDT |
| Largest winner / loser | 9,138.09 / -1,522.92 USDT |
| Median trade | -546.19 USDT |
| Average duration | 4.09 days (4 d 2 h) |

Per calendar year (from the submitted positions):

| Year | Trades | PnL USDT |
| --- | ---: | ---: |
| 2020 (from Nov) | 2 | -2,067.46 |
| 2021 | 25 | +25,833.91 |
| 2022 | 8 | -97.59 |
| 2023 | 20 | +27,976.54 |
| 2024 | 12 | +11,868.32 |
| 2025 | 14 | +6,292.03 |
| 2026 | 14 | +506.24 |

Three sub-windows (same document, separate runs, 100,000 USDT each, indicators warming up inside each window):

| Window | Trades | Net | PF | Max DD | Win rate |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2020-08-11 .. 2022-12-31 | 35 | +23,668.85 | 1.95 | 6.74% | 28.6% |
| 2023-01-01 .. 2024-12-31 | 28 | +30,665.38 | 3.41 | 6.19% | 50.0% |
| 2025-01-01 .. 2026-11-30 | 26 | +1,010.36 | 1.07 | 9.68% | 26.9% |

## Where the return comes from

The exits are not interchangeable, and splitting the PnL by exit reason is the most
important table in this README:

| Exit | Trades | Winners | PnL USDT |
| --- | ---: | ---: | ---: |
| 2 ATR stop | 35 | 0 | -40,888.97 |
| EMA(50) loss (`act.close`) | 35 | 9 | -8,593.58 |
| 48-bar time stop | 25 | 25 | +119,794.51 |

The 25 trades that survive the full eight days without losing the 50-bar mean or hitting
the stop are all winners, and they carry the whole net result. The EMA(50) exit is a
defensive rule (it gives back less than waiting for the stop) but it is not a profit
centre. A reader should treat this strategy as "cut the failed ignitions, keep the ones
that hold for a week" rather than a broad-based edge.

## Robustness

Every neighbour was rerun on the same data. The shipped cell is deliberately **not** the
best cell of the sweep - several neighbours beat it - and no single knob explains the
result. The full sweep is 40 rows from 38 distinct runs (`v4-trail-2atr` is a no-op
byte-identical to `v0-shipped`, and `v2-exit-ema50` was rerun as `w0`); all 40 rows are in
the appendix at the end of this README. The table below is the subset that moves one knob
at a time.

| Change from the shipped document | Trades | Net | PF | Max DD |
| --- | ---: | ---: | ---: | ---: |
| none (shipped) | 95 | +70.31% | 2.27 | 6.7% |
| exit EMA(10) | 110 | +20.36% | 1.46 | 7.0% |
| exit EMA(30) | 98 | +50.17% | 1.99 | 9.0% |
| exit EMA(40) | 98 | +58.56% | 2.07 | 8.8% |
| exit EMA(60) | 94 | +70.85% | 2.25 | 6.8% |
| time stop 24 | 106 | +44.61% | 1.88 | 5.9% |
| time stop 96 | 87 | +84.07% | 2.65 | 9.1% |
| stop 1.5 ATR | 99 | +58.17% | 1.91 | 8.5% |
| stop 2.5 ATR | 94 | +56.91% | 2.12 | 6.2% |
| stop 3 ATR | 92 | +49.72% | 2.10 | 6.2% |
| expansion 1.2 ATR | 133 | +80.67% | 2.04 | 9.4% |
| expansion 1.8 ATR | 58 | +35.62% | 1.96 | 9.7% |
| expansion 2.0 ATR | 45 | +15.11% | 1.51 | 10.8% |
| cooldown 24 | 86 | +84.05% | 2.71 | 5.8% |
| risk 0.5% / 2% | 95 / 95 | +38.57% / +100.54% | 2.24 / 2.38 | 5.6% / 10.2% |
| no EMA(200) filter | 142 (143 total) | +63.43% | 1.73 | 12.0% |
| close fraction 0.5 / 0.75 | 96 / 91 | +69.65% / +59.40% | 2.26 / 2.11 | 6.7% / 7.1% |
| no EMA(50) exit, time stop only | 88 | +88.12% | 2.48 | 7.8% |

39 of the 40 listed engine runs are profitable. The weakest is a stop anchored at the fill
price instead of the signal close (PF 0.82), which is a different risk rule, not a
parameter nudge. The expansion threshold is the one knob where the edge decays (PF 1.51 at
2.0 ATR in the EMA(50) family): the signal is a large but not extreme bar.

## Caveats

- **This is in-sample selection.** The concept family was chosen after screening many
  families on SOL and ETH history, and the parameters come from a 40-cell sweep on the
  same data. There is no holdout. The 2025-2026 window is the closest thing to one, and it
  is the weakest standalone run: +1,010.36 USDT (PF 1.07, win rate 26.9%). Treat the edge
  as plausible, not proven.
- **The profit is concentrated.** The top five trades are 59.7% of the net. Without the
  best trade the result is +61,173.88 USDT; without the top five, +28,321.70. The mean
  trade is 740.13 USDT (t = 2.55; bootstrap 95% CI 193.86-1,329.11 USDT, P(mean <= 0) = 0.3%,
  20,000 percentile resamples, numpy `default_rng(42)`), but the median trade is -546.19:
  most trades lose, a few pay for everything. Independent review also measured positive
  forward drift after the entry signal over the time-stop horizon, larger than what the
  exits capture - the stop and the EMA(50) exit give part of the signal back, and the
  profit comes from the few positions that survive the full eight days.
- **Buy-and-hold did far more in absolute return.** SOL went from 2.92 to 72.57 USDT over
  the window (+2,383%) with a 96.6% maximum drawdown. This strategy made +70.31% with a
  6.74% drawdown. Even on a crude return/drawdown ratio holding wins (24.7 against 10.4);
  the strategy is a low-exposure, risk-managed way to participate, not a way to beat
  holding SOL.
- **The time stop is doing much of the work.** 25 of 95 exits are the 48-bar clock, and
  they are all winners. A strategy whose main profit source is "positions that did not
  fail in eight days" is sensitive to the window length; the neighbours (24 and 96 bars)
  stay profitable but move the net between +44.61% and +84.07%.
- **Fees matter.** 3,993 USDT of the gross result went to 0.1% round-trip fees on 95
  trades.
- **The fill model is the engine default.** Market entries fill at the signal bar's close
  plus half the remaining range toward the bar extreme (92 of 95 buys have slippage, max
  2.26 USDT per SOL), which is why executed notionals can exceed their caps. Stops fill at
  the trigger price (35/35); a gap through a stop would fill worse, and none occurred on
  these 35 bars, but the engine does not model gap-through, so treat stop PnL as the
  optimistic case.
- **Long-only spot.** The venue is cash, so the strategy can only sit out bear phases; it
  has no way to profit from a downside ignition.
- **One market, one venue, one timeframe.** SOLUSDT 4h on SIM. Nothing here shows the
  idea transfers to other markets. A working note from the concept screen claims the same
  continuation drift on ETH, but the screen harness and the ETH data are not shipped, so
  that claim is unverified from this package.

## How this differs from existing community entries

On 2026-12-23 the repository had about 1,880 open pull requests (a moving number). The
nearest entries by mechanism are - and the volatility/expansion family is crowded, so this
list is not exhaustive:

- **#2559, wide-bar second close (OKX BTC-USDT 1h).** A wide bar only *arms* the setup;
  entry needs the next bar to close higher, with a DEMA(50) filter and a CMO cap, then a
  1.6R target and a breakeven trail. This strategy acts on the ignition bar itself,
  requires the close to be in the top 40% of the bar, and has no fixed R target: it holds
  until the 50-bar mean is lost, with a time stop.
- **#2914, momentum thrust, first breath (BTCUSDT 4h).** It measures a 30-bar ROC thrust
  and buys the first down-close pullback with a fixed percent stop and target. This one
  measures a single bar against ATR, buys the bar without waiting for a pullback, and
  exits on a moving mean.
- **#2319, CCI thrust with ADX regime gate (SOLUSDT 4h)** and the Donchian/ATR-expansion
  entries (#3323, #2430): those triggers are CCI or a Donchian level plus an ATR filter.
  This strategy uses neither a level nor CCI; the signal is the bar's own ATR-normalised
  displacement and where it closed.
- **#2744, volatility breakout with ATR filter.** It breaks a recent price range with an
  ATR filter and uses similar risk furniture (2 ATR stop, time stop, cooldown); the trigger
  is a level break, while this strategy has no level - it reacts to the bar's own
  close-to-close displacement and where it closed inside its range.
- **#2471, volatility-regime gate with a 2xATR stop.** There volatility regime is a *gate*
  on someone else's signal; here the expansion bar is the entry itself, the stop is
  anchored to the signal close, and the exit is a moving mean plus a time stop.

No entry I found combines this exact composite - single-bar ATR displacement, close-in-range
strength, an EMA(200) regime filter, an EMA(50) loss exit and a time stop on 4h SOL - but in
a family this crowded, expect overlap.

## Appendix: the full 40-row sweep

<details>
<summary>All 40 engine runs (38 distinct), including the rows that are not in the one-knob table above</summary>

Every row is one full engine run on the same catalog and window, 100,000 USDT starting
balance. The last column groups that full run's positions by close date (trades / net USDT
/ profit factor) - a comparison column, not separate runs; the standalone sub-window runs
of the shipped document are the three-row table above. `v4-trail-2atr` is a no-op
byte-identical to `v0-shipped`, and `v2-exit-ema50` was rerun as `w0`, so 40 rows are 38
distinct runs.

| Variant | Trades | Net USDT | PF | Max DD % | Sharpe | 2025-26 (n/PnL/PF) |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| v0-shipped | 104 | 45,385 | 1.95 | 6.4 | 0.77 | 30/6,462/1.56 |
| v1-stop-entry | 115 | -5,497 | 0.82 | 11.5 | -0.16 | 35/-3,062/0.61 |
| v10-closefrac-0.5 | 105 | 44,990 | 1.92 | 6.4 | 0.76 | 30/6,462/1.56 |
| v10-closefrac-0.75 | 99 | 36,968 | 1.86 | 6.8 | 0.66 | 28/6,456/1.60 |
| v11-exit-ema10 | 110 | 20,362 | 1.46 | 7.0 | 0.46 | 32/3,053/1.28 |
| v2-exit-ema50 (= w0) | 95 | 70,312 | 2.27 | 6.7 | 0.99 | 28/6,798/1.46 |
| v3-time-96 | 103 | 50,006 | 2.06 | 7.0 | 0.81 | 30/6,462/1.56 |
| v4-trail-2atr (no-op) | 104 | 45,385 | 1.95 | 6.4 | 0.77 | 30/6,462/1.56 |
| v5-expansion-1.2 | 150 | 47,667 | 1.65 | 10.8 | 0.71 | 45/-5,399/0.78 |
| v5-expansion-1.8 | 65 | 18,417 | 1.58 | 7.8 | 0.46 | 16/-4,218/0.55 |
| v5-expansion-2.0 | 47 | 4,121 | 1.17 | 9.4 | 0.15 | 11/-1,676/0.75 |
| v6-stop-1.5 | 106 | 35,879 | 1.62 | 8.3 | 0.59 | 31/3,742/1.31 |
| v6-stop-2.5 | 103 | 35,216 | 1.83 | 6.4 | 0.71 | 29/6,792/1.60 |
| v6-stop-3.0 | 103 | 28,178 | 1.77 | 6.0 | 0.68 | 29/6,134/1.62 |
| v7-cooldown-24 | 99 | 40,421 | 1.90 | 6.4 | 0.71 | 28/5,335/1.51 |
| v8-risk-0.5 | 104 | 22,665 | 1.89 | 4.3 | 0.74 | 30/4,052/1.51 |
| v8-risk-2 | 104 | 65,945 | 2.05 | 9.6 | 0.77 | 30/6,462/1.56 |
| v9-no-ema200 | 154 | 31,526 | 1.43 | 10.4 | 0.52 | 47/-1,104/0.95 |
| w0-ema50-base (**shipped**) | 95 | 70,312 | 2.27 | 6.7 | 0.99 | 28/6,798/1.46 |
| w1-ema30 | 98 | 50,174 | 1.99 | 9.0 | 0.80 | 28/3,950/1.30 |
| w2-ema40 | 98 | 58,558 | 2.07 | 8.8 | 0.86 | 28/7,046/1.47 |
| w3-ema60 | 94 | 70,852 | 2.25 | 6.8 | 0.98 | 28/6,178/1.38 |
| w4-ema50-time96 | 87 | 84,074 | 2.65 | 9.1 | 1.02 | 27/2,383/1.17 |
| w5-ema50-cd24 | 86 | 84,051 | 2.71 | 5.8 | 1.16 | 26/6,459/1.46 |
| w6-ema50-exp12 | 133 | 80,667 | 2.04 | 9.4 | 1.00 | 40/188/1.01 |
| w7-ema50-stop25 | 94 | 56,914 | 2.12 | 6.2 | 0.94 | 27/8,314/1.61 |
| w8-ema50-risk05 | 95 | 38,570 | 2.24 | 5.6 | 1.00 | 28/5,405/1.48 |
| x1-ema50-exp18 | 58 | 35,619 | 1.96 | 9.7 | 0.68 | 14/-3,195/0.74 |
| x2-ema50-exp20 | 45 | 15,109 | 1.51 | 10.8 | 0.39 | 11/-81/0.99 |
| x3-ema50-stop15 | 99 | 58,165 | 1.91 | 8.5 | 0.83 | 29/6,553/1.47 |
| x4-ema50-stop30 | 92 | 49,722 | 2.10 | 6.2 | 0.94 | 26/7,652/1.59 |
| x5-ema50-risk2 | 95 | 100,541 | 2.38 | 10.2 | 0.96 | 28/6,798/1.46 |
| x6-ema50-no-ema200 | 142 (143 total) | 63,429 | 1.73 | 12.0 | 0.81 | 43/-766/0.97 |
| x7-ema50-cf05 | 96 | 69,652 | 2.26 | 6.7 | 0.98 | 28/6,798/1.46 |
| x8-ema50-cf075 | 91 | 59,403 | 2.11 | 7.1 | 0.88 | 26/7,162/1.53 |
| y1-noema-time48 | 88 | 88,117 | 2.48 | 7.8 | 1.16 | 25/8,333/1.52 |
| y2-noema-time96 | 74 | 117,619 | 2.93 | 9.3 | 1.24 | 23/7,130/1.41 |
| y3-noema-time192 | 64 | 130,819 | 2.97 | 10.2 | 1.10 | 20/7,531/1.46 |
| y4-ema50-time192 | 84 | 96,059 | 2.90 | 9.8 | 0.98 | 27/2,383/1.17 |
| y5-ema50-time24 | 106 | 44,612 | 1.88 | 5.9 | 0.82 | 30/6,715/1.48 |

The last column shows why the shipped cell is not a comfortable choice: its 2025-2026
grouping is PF 1.46, w7 is higher at 1.61, and the expansion-1.8/2.0 family turns negative
there. Longer holds and a wider cooldown score higher in-sample - which is part of the
in-sample selection caveat, not evidence the shipped cell is optimal.

</details>
