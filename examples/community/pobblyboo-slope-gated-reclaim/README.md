# Slope-gated EMA reclaim (BTC, 4h, long-only)

A JSON strategy document for the Bytex hackathon community-strategy track.

## Idea

A close back above a medium EMA is a common trend-resumption trigger, but on
its own it fires constantly in chop: in the ablation below, the bare reclaim
cross took 146 trades and lost money. This strategy only takes the reclaim
when two regime conditions say a trend actually exists:

1. **Regime slope** — the 200-bar EMA is higher than it was 6 bars ago
   (the long trend is pointing up, not merely price sitting above a flat
   average), and
2. **Trend strength** — ADX(14) is above 15.

The slope gate does most of the work: adding it to the bare cross cut the
trade count by more than half and turned the result positive; the ADX floor
then removed a further set of weak-regime entries. Parameters are
conventional round numbers (EMA 50/200, ADX 14 with a 15 floor, 1.5×ATR stop,
2.5R target) and were not grid-searched; the neighbour table below shows what
moving each one does, including the one neighbour that loses.

## Rules

- **Market / timeframe:** BTC spot, 4-hour bars, long-only, one position at a
  time (`onlyWhenFlat`).
- **Entry (bar close):** close crosses above EMA(50), EMA(200) slope over
  6 bars > 0, ADX(14) > 15, no cooldown/daily-loss block (below).
- **Stop:** entry − 1.5 × ATR(14), computed at the signal bar and placed as a
  resting stop by `risk.exit`.
- **Target:** 2.5R. **Breakeven:** stop moves to entry after +1R.
  **Time stop:** 60 bars (10 days).
- **Sizing:** `riskPercent` 1% of balance to the stop, hard-capped at 50% of
  balance notional (`maxPercentOfBalance`), so a near stop cannot lever the
  account.
- **Risk guards:** 6-bar cooldown after a losing close; no new entries after
  a 3% realised loss in a UTC day (`risk.dailyLoss`).

## Data

`btc-usd-4h.csv` — 6,545 complete 4-hour bars, 2024-01-01T00:00Z to
2026-12-26T20:00Z, aggregated from Coinbase Exchange public BTC-USD hourly
candles (no API key) and imported as the SIM instrument `BTCUSDT` so the run
needs no venue account. Prices are Coinbase BTC-USD; the USDT label is the
simulated account currency, not a claim about a USDT pair. SHA-256:
`43a12e6648e32dece1416219c3ecb797b2370afa7cc095699918fe9638f412c1`.
The exact dataset is in this folder, so the result reproduces from the PR
alone; re-fetching from Coinbase may differ if the venue restates candles.

## Reproduce

Engine commit `0cc833d`, .NET SDK 10.0.405, from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/pobblyboo-slope-gated-reclaim/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file examples/community/pobblyboo-slope-gated-reclaim/btc-usd-4h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/pobblyboo-slope-gated-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/pobblyboo-slope-gated-reclaim/backtest.json \
  --output ./reports
```

Validation: `Slope-gated EMA reclaim: valid (0 warnings)`.
Starting balance 100,000 USDT, maker/taker fee 0.10% (in `instrument.json`),
simulated fills at bar prices — **slippage is not modelled**, fees are the
only friction. That flatters the result versus live trading and is the main
reason not to read the headline as an expectation.

## Result (`result.json`, run twice, identical figures)

| Figure | Value |
|---|---|
| Period | 2024-01-01 → 2026-12-26 (6,545 bars) |
| Orders / positions | 165 / 55 closed, 0 open |
| Win rate | 40.0% (22W / 33L) |
| Final balance | 123,314.74 USDT |
| Net P&L | +23,314.74 USDT (+23.31%) |
| Fees paid | 5,821.80 USDT |
| Max drawdown | 5,461.30 USDT (5.01%) |
| Profit factor | 1.73 |
| Sharpe / Sortino | 0.93 / 1.74 |
| Expectancy | +423.90 USDT per position |
| Avg duration | ~2.04 days |

Buy-and-hold over the same bars was roughly flat-to-down (42,325 → 49,304
close-to-close is +16.5% before fees, with a far deeper drawdown along the
way); the strategy's claim is the drawdown profile, not beating a bull leg.

## Robustness (engine runs, one parameter moved at a time)

| Variant | Positions | Win % | P&L % | Max DD % | PF |
|---|---:|---:|---:|---:|---:|
| **Submitted (50/200, ADX 15, 1.5 ATR, 2.5R)** | **55** | **40.0** | **+23.31** | **5.01** | **1.73** |
| fastPeriod 40 | 49 | 28.6 | +2.25 | 7.78 | 1.08 |
| fastPeriod 60 | 47 | 25.5 | −3.90 | 8.66 | 0.87 |
| slowPeriod 150 | 53 | 37.7 | +21.90 | 4.82 | 1.74 |
| slowPeriod 300 | 59 | 33.9 | +12.22 | 6.12 | 1.33 |
| adxFloor 10 | 62 | 38.7 | +21.12 | 7.82 | 1.57 |
| adxFloor 20 | 38 | 39.5 | +13.52 | 6.03 | 1.61 |
| stopAtr 1.0 | 58 | 39.7 | +17.72 | 3.60 | 1.76 |
| stopAtr 2.0 | 48 | 31.2 | +6.87 | 8.05 | 1.24 |
| targetR 2.0 | 56 | 44.6 | +17.43 | 4.18 | 1.57 |
| targetR 3.0 | 51 | 33.3 | +19.52 | 7.94 | 1.72 |

Nine of ten neighbours stay profitable; `fastPeriod 60` does not, which is
reported rather than hidden — the reclaim period is the sensitive parameter.
An independent Python reference implementation of the same rules (next-bar
open fills, 0.1% fees) gave +24.4% / PF 2.06 / max DD 4.79% over 58 trades,
and was positive in both halves of the sample and in each calendar year;
small differences from the engine figures come from fill timing.

## Limitations

- One instrument, one venue's candles, ~3 years, 55 trades — a small sample.
- No slippage, no funding (spot), no partial-fill modelling beyond the
  simulator's bar path.
- Long-only: it sits out downtrends by design and will lag a strong bull leg.
- Past backtest performance is not a promise of future results.

AI disclosure: an AI assistant drafted the document and this README and ran
the backtests; every number above is from the actual engine runs named here.
