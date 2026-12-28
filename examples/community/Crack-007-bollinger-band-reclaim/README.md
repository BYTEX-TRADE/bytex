# Bollinger band reclaim (community strategy)

A long-only mean-reversion strategy as a Bytex strategy document (JSON, schema 2.0). No C# is needed to run it.

## Idea

A close below the lower Bollinger band marks a washed-out excursion. This strategy does not buy the excursion
itself; it waits for the close to **reclaim** the lower band, and only while momentum is still washed out
(RSI below 35). The reclaim is the exhaustion signal: sellers pushed price outside the band and could not
keep the close there. The trade then targets a return to the mean — the middle band.

It is the opposite side of a breakout strategy: entries are against the last move, only after that move has
failed to hold a close outside the band.

## Market and timeframe

| | |
|---|---|
| Instrument (document) | `bx-market:v2/SIM/BTCUSDT` (spot) |
| Candle series | `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` — 1-minute bars |
| Backtest data | The engine's deterministic sample catalog (seed 7, see Reproduce) |
| Account in `backtest.json` | SIM cash, starting balances 1,000,000 USDT and 10 BTC |

The document's instrument and series are the SIM sample ones so a reviewer can reproduce the run with no
download. Pointing it at a real venue means changing `instruments`, `candleSeriesDefinitions` and the
backtest's data source to that venue's ids; the graph itself is venue-independent.

## Entry and exit rules

Entry — all must hold on a bar close, while flat and outside cooldown:

1. **Reclaim:** the close crosses back above the lower Bollinger band (`bbPeriod` 20, `bbK` 2.0) after closing
   below it (`cond.cross`, direction above, confirmed on bar close).
2. **Washed out:** RSI(14) is below `rsiMax` (35).
3. **Cooldown clear:** no entry within `cooldownBars` (12) bars after a losing position closed.

Exit — the `protect` (`risk.exit`) node manages every position from the fill:

- **Target:** the middle Bollinger band (the 20-bar mean), taken as a level.
- **Stop:** 1.5 × ATR(14) below the entry price (`stopAtr` 1.5). Anchoring to entry quantity rather than to a
  recent swing low matters here: after a dip, the recent range low sits almost on top of the entry, which
  makes a range-anchored stop noise-tight.
- **Time stop:** close after 90 bars regardless (`timeStopBars`).
- No trailing stop; the position is either right (mean reversion completes), stopped, or timed out.

## Position sizing and risk rules

- Market buy, `onlyWhenFlat` — at most one position, never averaged.
- Size is **10% of balance notional** (`percentOfBalance`, `sizePct` 10), so one trade commits about
  100,000 USDT of the 1,000,000 USDT sample account (≈2 BTC at sample prices).
- With the stop 1.5 ATR from entry, a stop-out costs roughly 0.03–0.04% of the sample account; the largest
  realized loss in the sample run was 381.52 USDT.
- The 12-bar cooldown after a losing close stops immediate re-entry into the same failed dip.
- Long-only spot: there is no short side and no leverage in this document.

### Parameters (document defaults)

| Parameter | Default | Meaning |
|---|---|---|
| `bbPeriod` | 20 | Bollinger period (bars) |
| `bbK` | 2 | Band width in standard deviations |
| `rsiPeriod` | 14 | RSI period (bars) |
| `rsiMax` | 35 | Entry requires RSI below this |
| `stopAtr` | 1.5 | Stop distance from entry, in ATR(14) |
| `sizePct` | 10 | Position notional, % of balance |
| `timeStopBars` | 90 | Close after this many bars |
| `cooldownBars` | 12 | Bars to wait after a losing close |

## Reproduce the backtest

From the repository root (run here on the current fork `main` with .NET SDK 10.0.405):

```sh
# 1. Generate the deterministic sample catalog: SIM BTCUSDT, 5000 one-minute bars,
#    seed 7 (TestData.RandomWalkBars, start price 50000, from 2025-01-01T00:00:00Z).
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the document against the catalog.
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Crack-007-bollinger-band-reclaim/strategy.json \
  --catalog ./catalog

# 3. Run the backtest. Writes reports/bollinger-band-reclaim-sample/result.json .
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Crack-007-bollinger-band-reclaim/backtest.json \
  --output ./reports
```

`result.json` in this directory is that run's `reports/bollinger-band-reclaim-sample/result.json`, copied
after the run. Re-running the commands above reproduces the figures below exactly (the engine is
deterministic on this data; only the wall-clock timestamps inside `result.json` differ between runs).

## Result on the sample catalog

Run `bollinger-band-reclaim-sample`, 5,000 one-minute bars,
2025-01-01T00:01:00Z → 2025-01-04T11:20:00Z. Currency is USDT unless stated.

| Figure | Value |
|---|---|
| Orders | 58 |
| Positions | 17 (17 closed, 0 open) |
| Win rate | 52.9% (9 winners, 8 losers) |
| Average duration | 37m 49s |
| USDT start → end | 1,000,000.00 → 998,474.71 |
| PnL (realized = total) | −1,525.29 (−0.15%) |
| Fees | 3,398.20 |
| Max drawdown | 1,705.45 (0.17%) |
| Expectancy | −89.72 USDT per position |
| BTC balance | 10.00 → 10.00 (flat at the end) |

## Reading the result honestly

Do not read this as a performance claim, for three reasons stated plainly:

1. **The data has no regimes to exploit.** The sample catalog is a seeded random walk. It exists so a reviewer
   can reproduce a run bit-for-bit with no data download, not as evidence that mean reversion works. (The
   generator's slight upward drift is a property of the sample generator, not a market view.)
2. **Fees dominate at 1 minute.** Gross of fees the sample run is +1,872.91 USDT; taker fees at the SIM
   instrument's 0.10% per side cost 3,398.20 USDT over 17 round trips, because the lower-band→middle-band
   distance on 1-minute bars is barely larger than the 0.20% round-trip fee. Expectancy before fees is
   positive, after fees negative — on this timeframe and fee schedule the configuration as-is should not be
   traded live.
3. **Parameters are textbook defaults, not fitted.** 20/2 Bollinger, RSI 14/35, 1.5 ATR stop are the
   conventional starting values, chosen before looking at the result. The two design choices worth reviewing
   are the entry-anchored ATR stop (above) and the 10%-of-balance notional cap (above).

A serious follow-up would re-run the same document on real BTCUSDT data at a longer timeframe (where band
distances are large relative to fees) and with maker execution, and report that separately.

## Files

| File | What |
|---|---|
| `strategy.json` | The strategy document (schema 2.0) |
| `backtest.json` | Runnable backtest configuration against `./catalog` |
| `result.json` | Engine result from the run above (`reports/bollinger-band-reclaim-sample/result.json`) |
| `README.md` | This file |
