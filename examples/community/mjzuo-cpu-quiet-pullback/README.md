# Quiet pullback — volatility-ratio gated (MJzuo-cpu)

Long-only BTC/USDT spot on 1-hour bars, as a version 2 strategy document
(`strategy.json`). No C# and no plugin are needed.

## The idea

A pullback inside an uptrend can be two different things: an orderly pause
that resumes, or the first leg of a disorderly move. Price alone does not
separate them well, so this strategy also asks whether volatility is
expanding. Entry requires **all** of the following on the same hourly close:

1. **Trend**: close above the 96-bar (4-day) EMA, and that EMA's 24-bar
   slope is positive.
2. **Pullback**: close below the 48-bar (2-day) EMA — price has actually
   pulled back, this is not a breakout chase.
3. **Turn**: RSI(14) crosses back up through 48.
4. **Quiet volatility**: ATR(14) / ATR(72) < 1.0 — short-horizon volatility
   is not expanding against its 3-day baseline.

The claim under test is condition 4. Setting `maxVolRatio` to a large value
disables it, which is the ablation reported below.

## Risk rules

- Market buy, sized by `riskPercent` 0.5% of balance against a stop
  2.5 × ATR(14) below entry, hard-capped at 20% of balance notional.
- Target 2R; stop trails to breakeven after +1R; 168-bar (7-day) time stop.
- One position at a time (`onlyWhenFlat`, entry/manage phases), 24-bar
  cooldown after any close.
- Fees are the instrument's 0.1% maker/taker (Binance spot standard tier,
  no BNB discount), charged by the simulated venue on every fill.

## Data

Real archived bars, not synthetic: Binance spot BTCUSDT 1h klines,
2023-01-01 00:00 UTC to 2025-12-31 23:00 UTC, 26,303 bars, from the public
archive at data.binance.vision (no account or key needed). One hourly bar
is missing in the source (2023-03-24 13:00 UTC); it is left missing, not
filled. `prepare-data.py` in this directory downloads the 36 monthly files,
normalises the 2025 microsecond timestamps to milliseconds, and writes the
CSV. The CSV used for the submitted result hashes to:

```
sha256 17c78831976b281aae9e1f4c10f7f0f1598b45440354977e123c3f9e180ec96d
```

Bar timestamps are the Binance `open_time` of each hour. The instrument
definition (`instrument.json`: tick 0.01, step 0.00001, 0.1%/0.1% fees) is
written by hand because the Binance REST API is geo-restricted from the
machine this was run on; the archive download is not.

## Reproduce

From the repository root, engine commit `0cc833d`:

```sh
python3 examples/community/mjzuo-cpu-quiet-pullback/prepare-data.py btcusdt-1h-2023-2025.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/mjzuo-cpu-quiet-pullback/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h-2023-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/mjzuo-cpu-quiet-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/mjzuo-cpu-quiet-pullback/backtest.json --output ./reports
```

Validator: valid, 0 warnings (with and without the catalog). Rerunning the
backtest reproduces the submitted `result.json` exactly, apart from the
run timestamps and elapsed time.

## Result (submitted `result.json`)

Start 100,000 USDT, no BTC. All figures USDT.

| Figure | Value |
| --- | --- |
| Orders / positions | 117 / 39 (all closed, all long) |
| Win rate | 46.2% (18 winners, 21 losers) |
| Final value | 103,360.25 (+3.36%) |
| Realised PnL | +3,360.25 |
| Commissions | 1,598.27 |
| Max drawdown | 2,770.61 (2.65%) |
| Sharpe / Sortino | 0.63 / 1.12 |
| Profit factor | 1.66 |
| Expectancy | +86.16 per position |
| Avg duration | 23.4 hours |
| Exits | 18 target, 21 stop (incl. breakeven trails) |

Per calendar year of exit (same continuous run, not separate reruns):

| Year | Positions | Wins | Realised PnL (USDT) | BTC buy-and-hold that year |
| --- | ---: | ---: | ---: | ---: |
| 2023 | 16 | 8 | +1,675.22 | +155.8% |
| 2024 | 10 | 5 | +1,751.76 | +120.3% |
| 2025 | 13 | 5 | −66.73 | −7.2% |

Context, stated plainly: BTC rose about +430% over the full window, so
+3.36% with at most 20% of the balance deployed is a low-exposure,
low-drawdown result, not a return that competes with holding. The
interesting question is only whether the entry filter separates good
pullbacks from bad ones.

## Ablation and sensitivity (same data, one change at a time)

| Variant | Return | Positions | Win rate | Profit factor | Fees (USDT) | Max DD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Submitted (gate < 1.0) | +3.36% | 39 | 46.2% | 1.66 | 1,598 | 2.65% |
| Gate disabled (`maxVolRatio` 10) | +2.03% | 56 | 39.3% | 1.22 | 2,226 | 2.95% |
| Gate loosened to 1.2 | +2.24% | 54 | 38.9% | 1.28 | 2,187 | 2.81% |
| Stop 2.0 ATR instead of 2.5 | +1.25% | 40 | 37.5% | 1.27 | 1,624 | 2.03% |
| Stop 3.0 ATR | +2.05% | 37 | 35.1% | 1.36 | 1,513 | 2.95% |
| Target 2.5R instead of 2R | +2.78% | 38 | 34.2% | 1.53 | 1,560 | 2.65% |
| Trend EMA 144 instead of 96 | +1.74% | 49 | 38.8% | 1.24 | 1,990 | 2.74% |
| RSI trigger 45 instead of 48 | +1.13% | 64 | 34.4% | 1.11 | 2,584 | 2.39% |
| Pullback EMA 36 instead of 48 | +1.75% | 67 | 38.8% | 1.16 | 2,712 | 3.52% |

The gate removed 17 of 56 entries; the removed set was net negative, which
is the evidence for the hypothesis on this window. Neighbouring parameter
values stay positive, with returns falling as turnover (and therefore
fees) rises — the faster pullback EMA nearly doubles the position count
and gives back about half the return in commissions.

## Honest caveats

- **Parameters were chosen after seeing this full 2023–2025 window.** The
  first version tried (24-bar pullback EMA, RSI 45, 2 ATR stop) lost
  −3.35% over 102 positions; the submitted values came from the
  sensitivity runs above. This is in-sample selection, so treat +3.36% as
  an upper bound, not an expectation. 2025, the most recent year, was
  slightly negative.
- 39 positions is a small sample; a handful of trades move every figure.
- Fills are the simulated venue's: bar-path fills, no order-book depth,
  no slippage beyond the bar model, and a flat 0.1% fee. Live results
  would differ.
- Long-only spot in a window where BTC mostly rose. Nothing here tests a
  bear market.

AI assistance was used to write the document, the data script and this
README; every number above comes from running the engine on the archived
data described, and the commands to reproduce them are included.
