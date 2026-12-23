# EMA pullback + RSI recovery (brojir)

Long-only trend-pullback strategy as a version 2 strategy document
(`strategy.json`). Original entry for the community strategy track; it is not
a parameter change of a shipped example — the shipped examples are an EMA
cross, a breakout retest, and a support bounce, while this one only enters on
a pullback to the fast EMA inside an established uptrend, confirmed by RSI
recovering through a level.

AI disclosure: **Yes** — this strategy, its backtest, and this README were
produced with AI assistance, then validated and run on the engine as shown
below.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated venue), spot, long only.
- Input: 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`),
  evaluated at bar close.

## Rules

Entry (all must hold on the same bar close, only when flat):

1. Trend up: EMA(20) > EMA(50).
2. Pullback: close is above EMA(20) but within 0.35% of it
   (`ind.distance` in percent, between 0 and `pullbackBandPct`).
3. RSI(14) crosses up through 45 (`rsiRecovery`) on that bar — momentum
   recovering from the pullback, not chasing strength.

Exit / risk (`risk.exit` on the opened position):

- Protective stop 2.0 × ATR(14) below the fill (`atrMult`).
- Target at 2R.
- Stop trails to breakeven after +1R.
- Time stop after 240 bars.

Sizing: `riskPercent` 0.5% of balance measured against the fast-EMA level
wired into the order's stop input (the pullback invalidation level), capped
at 5% of free balance notional (`maxPercentOfBalance`). The cap matters: the
entry sits very close to the fast EMA, so uncapped risk-percent sizing asks
for a very large position; in testing a 25% cap produced far larger fees and
partial-fill noise for no better result.

Parameters (defaults in `strategy.json`): `fastPeriod` 20, `slowPeriod` 50,
`rsiPeriod` 14, `rsiRecovery` 45, `pullbackBandPct` 0.35, `atrMult` 2.0,
`riskPct` 0.5.

## Data

Generated sample data, exactly reproducible: the examples project's seeded
random walk (`TestData.RandomWalkBars`, seed 7, start price 50,000 USDT,
1-minute bars from 2025-01-01T00:00Z). 20,000 bars =
2025-01-01T00:01Z → 2025-01-14T21:20Z. Fees/fills are the simulated venue's
defaults for this instrument (maker/taker 0.1% in the sample instrument
definition; market orders pay taker). Starting balances 1,000,000 USDT +
10 BTC. Engine commit: `a0e400c` ("Hackathon (#2)").

Honest limits: this is synthetic data with a built-in upward drift
(`(random - 0.48) * price * 0.002` per bar in the generator), so a long-only
trend strategy is flattered by construction and these figures say nothing
about real BTC. The run proves the document validates, trades, sizes, and
exits as described — it is not evidence of an edge. Fees (4,357.78 USDT)
are roughly 4× the realized PnL, which is the main lesson of the run.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/brojir-ema-pullback-rsi/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/brojir-ema-pullback-rsi/backtest.json --output ./reports
```

Validator: `EMA pullback + RSI recovery: valid (0 warnings)`.
The engine writes `reports/brojir-ema-pullback-rsi/result.json`; the copy
submitted here is `result.json` in this directory.

## Result (checkable figures, USDT)

From `result.json` / engine summary of the run above:

- Orders 137, positions 44 (43 closed, 1 open at end), win rate 48.8%
  (21 winners / 22 losers), average duration 1h46m.
- USDT: start 1,000,000.00, end 950,933.56 (the difference is mostly BTC
  bought and still held: BTC 10.00 → 10.53), total PnL +1,141.70 (+0.11%),
  realized +985.32, unrealized +156.38, fees 4,357.78.
- Max drawdown 885.36 USDT (0.09%), profit factor 1.37, expectancy +24.08
  USDT per closed position. Sharpe/Sortino as printed (4.91 / 10.38) are
  annualised from 1-minute synthetic bars — do not read them as real.

## Sensitivity (same data, one parameter changed at a time)

Run during development with `parameterOverrides`; reported so the defaults
are not mistaken for a tuned optimum:

| Variant | Positions | Win rate | PnL (USDT) | Fees (USDT) |
| --- | ---: | ---: | ---: | ---: |
| Submitted defaults (ATR 2.0) | 44 | 48.8% | +1,141.70 | 4,357.78 |
| `atrMult` 1.5 | 52 | 56.9% | −7.14 | 5,156.45 |
| `rsiRecovery` 50 | 185 | 51.6% | −5,311.48 | 18,417.09 |
| `rsiRecovery` 42 | 5 | 40.0% | −197.48 | 500.37 |
| EMA 10/30 | 18 | 47.1% | −273.79 | 1,751.46 |
| `pullbackBandPct` 0.15–0.6 | 52 | 56.9% | −7.14 | 5,156.45 |

Notes: the pullback band did not bind in this sample (when RSI crossed up,
price was already inside the band), and `rsiRecovery` is the sensitive knob —
50 churns and fees kill it, 42 barely trades. `atrMult` 2.0 was kept over 1.5
because the wider stop churns less, not because the sample proves it better.
