# Squeeze release with VWAP acceptance

Long-only volatility-expansion strategy, submitted for the DoraHacks
**Community strategy** track. Participant: RaysArys.

## Idea

Most breakout entries fire on any range break, including breaks out of
already-wide, noisy ranges where the move is mostly fees. This strategy only
trades a break that comes out of **compression**:

1. **Squeeze (regime):** Bollinger Bands (20, 2σ) sit entirely inside the
   Keltner channel (EMA 20 ± 2 × ATR(10)) for at least 8 consecutive bars.
   Realised volatility is low relative to the ATR-based channel.
2. **Release (trigger):** while that squeeze is still registered, a bar
   closes above the Keltner upper band.
3. **Acceptance (filter):** that close must also be above the daily VWAP, so
   the break is happening on the side of the day's volume-weighted mean that
   buyers have been defending, not into it.

It is deliberately not an EMA-cross/pullback, a dip-buy mean reversion, or a
plain Donchian/Keltner breakout: without the preceding compression and the
VWAP condition, the same Keltner break does not trade.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (the document retargets to a live BTCUSDT market
  by changing the one `marketKey`).
- Input: 1-minute last-price candles, evaluated at bar close.

## Entry, exit, sizing, risk

- **Entry:** market buy when all of (squeeze held ≥ 8 bars, close crosses
  above Keltner upper, close > daily VWAP, post-loss cooldown clear) hold.
  One position at a time (`onlyWhenFlat`).
- **Sizing:** risk 0.5% of balance against the stop distance, capped at 20%
  of balance notional (`riskPercent` + `maxPercentOfBalance`).
- **Stop:** Keltner middle line minus 0.25 × ATR(14).
- **Target:** 2.5R. **Trail:** stop to breakeven after +1R.
- **Time stop:** 240 bars. **Cooldown:** no new entry for 60 bars after a
  losing position closes.

Parameters (`squeezeBars`, `kcMult`, `riskPct`, `targetR`) are document
parameters and can be swept with `parameterOverrides`.

## Data

Deterministic synthetic data from the repository's own sample generator — no
download, subscription, or redistribution question:

- Engine commit: `a0e400c`
- Generator: `write-sample-catalog ./catalog 20000`
  (`examples/Bytex.Examples/TestData.cs`: seeded random walk, **seed 7**,
  start price 50,000, 1-minute bars from 2025-01-01T00:01Z,
  20,000 bars to 2025-01-14T21:20Z; drift term `(U-0.48) × price × 0.002`)
- Instrument fees in the sample definition: maker 0.1%, taker 0.1%.
- Catalog file SHA-256 (regenerating with the command above should match):
  - bars parquet: `360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93`
  - instrument json: `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`

This is synthetic data with a built-in upward drift; the result below
demonstrates the document runs end-to-end and how the rules behave, **not**
that the strategy is profitable on a real market.

## Reproduce

From the repository root, with .NET SDK 10:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/raysarys-squeeze-vwap-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/raysarys-squeeze-vwap-release/backtest.json --output ./reports
```

`backtest.json` starts a cash SIM account with 100,000 USDT, no parameter
overrides. The engine writes `reports/raysarys-squeeze-vwap-release/result.json`;
the submitted `result.json` is that file from the run reported here.

## Result (submitted run)

Validator: `valid (0 warnings)`.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Orders / positions | 57 orders, 18 positions (18 closed, 0 open) |
| Win rate | 38.9% (7 winners, 11 losers) |
| Start → end | 100,000.00 → **100,086.52 USDT** |
| PnL | **+86.52 USDT (+0.09%)**, all realised |
| Commissions | 721.98 USDT |
| Max drawdown | 395.43 USDT (0.39%) |
| Profit factor | 1.11 |

Honest read: this is roughly breakeven after fees on synthetic data. Fees
(721.98) are ~8× the net PnL, which is the main thing the run demonstrates —
at 1-minute bars with 0.1% taker fees, the edge has to clear a large cost
hurdle, and this configuration barely does.

## Parameter neighbourhood (same data, overrides only)

| Override | Positions | PnL (USDT) | Fees | Max DD |
| --- | ---: | ---: | ---: | ---: |
| (submitted defaults) | 18 | +86.52 | 721.98 | 395.43 |
| `squeezeBars: 20` (with `kcMult: 1.5`) | 23 | −104.75 | 921.68 | 431.58 |
| `kcMult: 1.5` | 47 | −890.21 | 1,876.33 | 1,019.58 |
| `kcMult: 1.25` | 57 | −2,271.08 | 2,256.39 | 2,271.08 |
| `targetR: 1.5` (with `kcMult: 1.5`) | 50 | −960.44 | 1,994.39 | 978.55 |
| `squeezeBars: 20, kcMult: 2, targetR: 1.5` | 13 | +43.68 | 520.90 | 234.54 |

Narrower Keltner widths trade far more often and lose to fees; the submitted
2.0×ATR width (the standard Keltner setting, matching the Bollinger k) is the
least-bad neighbourhood, not a tuned optimum. Treat all of this as
synthetic-data behaviour, not evidence about BTCUSDT.

## AI disclosure

This strategy document and README were drafted with AI assistance. The
validation and backtest above were run for real with the commands shown, and
the numbers are the engine's own output. I reviewed the rules and reran the
commands myself before submitting. Backtest/synthetic data only — no exchange
keys, no live trading.
