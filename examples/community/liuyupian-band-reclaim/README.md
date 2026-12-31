# Band reclaim mean reversion

Long-only mean reversion for ranging markets, as an Engine v2 strategy document
(`strategy.json`). It buys a washout that is already recovering — not the falling
knife itself — and only while the market is ranging rather than trending.

## Idea

A close below the lower Bollinger band marks a short-term washout. Buying the
first close back **above** the lower band (the "reclaim") waits for evidence
that sellers are done, instead of catching the move down. Two filters keep the
trade honest:

- **RSI(14) still below 40** — the reclaim must come from a genuinely washed-out
  reading, not from an ordinary dip in an uptrend.
- **ADX(14) below 25** — mean reversion is a ranging-market trade. In a strong
  trend the lower band is a level price walks along, so trending conditions are
  skipped entirely.

The band is deliberately wide (60 bars, 2.5 sigma) and the target is the
**upper** band, not the middle. On 1-minute bars with 0.1% taker fees, a tight
band's middle is closer than the round-trip fee; my first version (20 bars,
2 sigma, middle-band target) confirmed this the expensive way — 90 trades,
3.3% win rate, −4.71% over the same data, with fees of 4,384 USDT on a
100,000 USDT account. Widening the band and aiming across it is what makes the
trade size of the move larger than its cost.

## Rules

- **Market / input:** SIM BTCUSDT spot, 1-minute bars (`last`), evaluated at bar close.
- **Entry (all must hold, only when flat):** close crosses above the lower
  Bollinger band (60, 2.5σ); RSI(14) < 40; ADX(14) < 25; not in post-loss cooldown.
- **Exit:** protective stop 2 ATR(14) below the lower band; take-profit at the
  upper Bollinger band; time stop after 720 bars (12 hours) if neither hits.
- **Position sizing:** risk-based — 0.25% of balance risked to the stop,
  capped at 25% of the free quote balance.
- **Risk rules:** one position at a time; 120-bar cooldown after a losing exit;
  no shorting, no averaging down.

All thresholds are document parameters (`bbPeriod`, `bbK`, `rsiMax`, `adxMax`,
`stopAtr`, `riskPct`, `cooldownBars`, `timeStopBars`), so a sweep can vary them
without editing the graph.

## Backtest

Data is the repository's own deterministic synthetic catalog — no external
data, nothing to redistribute. `TestData.RandomWalkBars` uses seed 7, a
50,000 USDT start price and 1-minute bars from 2025-01-01T00:00Z, so the same
command regenerates the identical dataset on any machine:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes 20,000 SIM BTCUSDT 1-minute bars covering
2025-01-01 00:01 UTC → 2025-01-14 21:20 UTC. The instrument carries 0.1%
maker / 0.1% taker fees. Starting balance is 100,000 USDT, no BTC
(`backtest.json`); no parameter overrides and no seed beyond the generator's
fixed seed 7.

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/liuyupian-band-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/liuyupian-band-reclaim/backtest.json --output ./reports
```

Validation result: `Band reclaim mean reversion: valid (0 warnings)`.

## Results (check these against `result.json`)

All figures in USDT unless stated; the account starts and ends flat in BTC.

| Figure | Value |
| --- | --- |
| Bars processed | 20,000 |
| Orders | 81 |
| Fills | 71 |
| Positions (closed / open) | 27 (27 / 0), all long |
| Winners / losers | 15 / 12 (win rate 55.6%) |
| Starting value | 100,000.00 USDT |
| Final value | 99,894.90 USDT |
| Net P&L | −105.10 USDT (−0.11%) |
| Total commissions | 1,350.36 USDT |
| Max drawdown | 447.64 USDT (0.45%) |
| Profit factor | 0.94 |
| Expectancy | −3.89 USDT per position |
| Average position duration | 1 h 05 min |

Honest read: on this synthetic series the strategy is roughly break-even
before costs and slightly negative after them — commissions (1,350 USDT) are
more than ten times the net loss. The win rate and drawdown say the entry
filter works; the expectancy says 0.1% taker fees on 1-minute bars are still
the dominant term. I tried four parameter sets on this dataset (the tight-band
original above, this one, a stricter RSI/ADX variant with only 2 trades, and a
120-bar middle-band variant at −0.76%) and submitted the design I can defend,
not a curve-fit winner — none of the four was profitable after fees.

Rerunning the backtest command reproduces every figure above exactly;
`result.json` differs between runs only in its run timestamps and elapsed time.

## Caveats

- Synthetic random-walk data with a slight upward drift; it validates the
  mechanics and the fee arithmetic, not real-market edge.
- Long-only spot; a falling market offers no short side.
- The upper-band target moves as the band recomputes, so exits are path-dependent.

## Second dataset: real BTCUSDT 1-hour bars (3 years)

The synthetic run above validates mechanics; this run checks the same
document against the real market. The protocol was fixed before running:
identical logic and parameters, with exactly one change — candle aggregation
from 1-minute to 60-minute bars (`strategy-1h.json` differs from
`strategy.json` only in `step` and the description text) — because the
synthetic result identified 0.1% taker fees on 1-minute bars as the dominant
cost. Bar-count parameters are not rescaled, so on 1-hour bars the Bollinger
period is 60 hours, the time stop 720 hours (30 days) and the post-loss
cooldown 120 hours (5 days).

Data is real BTCUSDT 1-hour klines from Binance's public market-data API
(`https://data-api.binance.vision/api/v3/klines`, no key required),
2024-01-01T00:00Z to 2026-12-27T23:00Z, 26,208 contiguous bars. The data is
not redistributed here; `fetch_btcusdt_1h.py` regenerates the exact CSV
(SHA-256 `ab455809093c0cd564cff6fb68d55255fd7964fb295a821cf9860822dc37aa09`
for the copy used here — a later fetch of the same fixed window should match).
Same SIM instrument and fees as above (0.1% maker / 0.1% taker), same
100,000 USDT start. From the repository root:

```sh
python3 examples/community/liuyupian-band-reclaim/fetch_btcusdt_1h.py
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 0
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/liuyupian-band-reclaim/strategy-1h.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/liuyupian-band-reclaim/backtest-1h.json --output ./reports
```

Validation: `valid (0 warnings)`. Results (check these against
`result-1h.json`):

| Figure | Value |
| --- | --- |
| Bars processed | 26,208 |
| Orders / fills | 105 / 70 |
| Positions (closed / open) | 35 (35 / 0), all long |
| Winners / losers | 12 / 23 (win rate 34.3%) |
| Exits | 12 target, 23 stop, 0 time-stop |
| Starting value | 100,000.00 USDT |
| Final value | 100,142.21 USDT |
| Net P&L | +142.21 USDT (+0.14%) |
| Total commissions | 1,739.96 USDT |
| Max drawdown | 4,345.09 USDT (4.29%) |
| Profit factor | 1.01 |
| Expectancy | +4.06 USDT per position |
| Average position duration | ~2 days 3 hours |
| Buy-and-hold, same window | +16.35% (42,283.58 → 49,195.43) |

Honest read: roughly break-even after fees over three years, while simply
holding BTC made +16.35%. The strategy was in the market only ~7% of hours,
so it neither captured the trend nor paid for it. What the run does confirm
is the diagnosis from the synthetic dataset: on 1-hour bars fees (1,740 USDT
across 35 trades) no longer swamp the gross edge, and the wide 2.5σ band is
load-bearing — a predeclared sensitivity check (bbPeriod 40/60/80 × bbK
2.0/2.5, all cells run, none selected from; raw summaries in
`sensitivity-summaries.json`) loses 2.7–4.1% in every 2.0σ cell, while at
2.5σ the results are −2.46% (40), +0.14% (60, submitted) and +0.97% (80).
That spread is the honest summary: a thin, period-sensitive mean-reversion
edge that survives fees at 1-hour scale, not a robust one. Rerunning the
backtest reproduces every figure exactly.
