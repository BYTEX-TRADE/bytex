# Squeeze release, money-flow confirmed

Long-only BTCUSDT on 4-hour bars, as an Engine v2 strategy document
(`strategy.json`). Community-strategy submission for the Bytex DoraHacks
hackathon.

> **Honest headline:** +4.57% over three years after 0.10%-per-side fees,
> profit factor 1.38, max drawdown 7.16% — positive, but well behind
> buy-and-hold over the same window (BTC 42,475.23 → 49,282.20 USDT,
> +16.0% on the dataset's first/last 1h closes). 30 closed positions is a small
> sample; this is a reproducible document with a modest result, not a profit
> claim. The same rules on 1-hour bars lost 12.01% (139 positions, fees
> 6,678 USDT) — at 1h the fee load eats the edge, which is why the submitted
> document runs on 4h bars.

## Idea

Volatility compression tends to resolve into a directional move. The
strategy waits for a Bollinger/Keltner **squeeze**, then only takes the
upward release when money flow confirms and the larger trend agrees:

1. **Squeeze (arms a latch):** Bollinger Bands (20, 2σ) inside the Keltner
   Channel (EMA 20 ± 1.5 × ATR 10) for at least 6 consecutive 4h bars.
   `flow.latch` remembers the squeeze; it disarms when price closes below
   the EMA 100 trend filter.
2. **Release trigger:** close crosses above the upper Bollinger Band
   (bar-close confirmation).
3. **Confirmation:** MFI(14) > 55 (money flowing in, not just price moving)
   and close above EMA(100).
4. **Cooldown:** no new entry for 24 bars (4 days) after a losing close.

## Risk rules

- **Sizing:** risk 1% of balance per trade (`riskPercent`), capped at 25%
  of balance notional; one position at a time (`onlyWhenFlat`).
- **Stop:** Bollinger middle band minus 0.5 × ATR(14), placed by
  `risk.exit` when the position opens.
- **Target:** 2.5R. **Trail:** stop moves to breakeven after +1R.
- **Time stop:** 72 bars (12 days).

Parameters exposed for sweeps: `bbPeriod`, `bbK`, `kcK`, `squeezeBars`,
`mfiFloor`, `riskPct`.

## Data

- `btcusdt-4h.csv` — 6,552 BTCUSDT 4h bars, 2024-01-01 00:00 UTC →
  2026-12-27 20:00 UTC, aggregated from Binance public 1h klines
  (`data-api.binance.vision`, symbol BTCUSDT, interval 1h,
  2024-01-01 → 2026-12-28 UTC) into UTC-aligned 4h bars
  (open = first, high/low = extremes, close = last, volume = sum).
  SHA-256: `ac05703ed6bbeac42858a05a11c5b58502909066ae7dca54c180f852abfd0be6`
- `btcusdt-sim.json` — SIM instrument definition (price precision 2, size
  precision 5, maker/taker fee 0.001 each).
- Starting balance 100,000 USDT, cash account, simulated venue; fees are
  the only friction modelled (no slippage beyond bar-price fills).

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
From the repository root:

```sh
dotnet build src/Bytex.Cli -c Release
B=src/Bytex.Cli/bin/Release/net10.0/bytex
D=examples/community/alexnababan4-squeeze-release

$B documents validate --document $D/strategy.json
# Squeeze release, money-flow confirmed: valid (0 warnings)

$B catalog add-instrument --path ./catalog --file $D/btcusdt-sim.json
$B catalog import-csv --path ./catalog --file $D/btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/240/last/provider
# Imported 6552 bars

$B documents validate --document $D/strategy.json --catalog ./catalog
# valid (0 warnings)

$B backtest --config $D/backtest.json --output ./reports
```

`reports/squeeze-release-mfi/result.json` is the submitted `result.json`.
The backtest was run twice; every figure below was identical (only the
run timestamps/elapsed fields differ).

## Result (USDT)

| Figure | Value |
| --- | --- |
| Period | 2024-01-01 → 2026-12-28 UTC (6,552 bars) |
| Orders / positions | 93 / 30 closed, 0 open |
| Win rate | 30.0% (9 winners, 21 losers) |
| Final balance | 104,572.18 (from 100,000) |
| Net P&L | +4,572.18 (+4.57%) |
| Fees | 1,507.96 |
| Max drawdown | 8,068.01 (7.16%) |
| Profit factor | 1.38 |
| Sharpe / Sortino | 0.40 / 0.67 |
| Expectancy | +152.41 per position |
| Avg winner / loser | +1,843.35 / −572.28 |

## Limitations

- 30 trades over three years: the edge, if any, is not statistically
  established. A handful of large winners carry the result
  (largest winner +3,116.76).
- Long-only with an EMA 100 gate: it sits out downtrends by design and
  will lag buy-and-hold in a strong bull market, as it did here.
- The latch can stay armed for a long time in an uptrend, so a later
  Bollinger breakout may fire without a fresh squeeze immediately before
  it; the MFI and trend filters are what guard those entries.
- Simulated fills at bar prices with 0.10% fees; no slippage, funding, or
  partial-fill modelling.

AI assistance was used to build and verify this submission; every number
above is from the actual Engine runs described.
