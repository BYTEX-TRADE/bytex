# Volatility-filtered mean reversion

A long-only mean-reversion strategy document (Engine strategy document format v2) that buys a statistically stretched dip **only while volatility is contained**. The idea is to separate "oversold in a calm market" (where reversion is plausible) from "falling knife in a disorderly sell-off" (where the same oversold readings keep getting more oversold).

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget by editing the single `instruments` entry).
- Input: 1-minute last-price candles, evaluated on bar close.

## Entry (all three must hold on the same bar close)

1. **Stretched**: z-score of the close over 50 bars ≤ −1.8.
2. **Oversold**: RSI(14) ≤ 38.
3. **Calm**: ATR(14) ≤ 1% of price. This is the filter that keeps the strategy out of panic regimes, where mean-reversion entries systematically catch falling knives.

## Exit and risk

- Position sizing: risk 0.5% of balance on the stop (`riskPercent`), capped at 20% of balance notional (`maxPercentOfBalance`).
- Stop: 1% below the fill. The order node is wired a stop price of 0.99 × close so risk sizing can measure the distance.
- Target: 1.5R. Trail to breakeven after 0.8R. Time stop after 240 bars (4 hours on 1-minute bars).
- One position at a time (`onlyWhenFlat`, entry phase deactivates while in a position).

All thresholds are document parameters (`zPeriod`, `zEntry`, `rsiCap`, `atrPctCap`, `riskPct`, `stopPct`) and can be swept without editing the graph.

## Reproduce the reported figures

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.

Data is the repository's own seeded synthetic sample catalog — deterministic, no download, no subscription. `write-sample-catalog` generates 20,000 one-minute random-walk bars for SIM/BTCUSDT (seed 7, start price 50,000, from 2025-01-01 UTC; see `examples/Bytex.Examples/TestData.cs`). Starting balances: 1,000,000 USDT + 10 BTC, cash account, default simulated-venue fees/fills.

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xyl333fyq-volatility-mean-reversion/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xyl333fyq-volatility-mean-reversion/backtest.json --output ./reports
```

The validator reports `valid (0 warnings)`. The backtest writes `reports/xyl333fyq-volatility-mean-reversion/result.json`; the copy submitted here is that file.

## Reported result (synthetic data — read the caveat)

| Figure | Value |
|---|---|
| Bars / period | 20,000 one-minute bars, 2025-01-01 → 2025-01-14 UTC |
| Orders | 348 |
| Positions | 59 (58 closed, 1 open at end) |
| Win rate | 67.2% (39 winners / 19 losers) |
| USDT PnL | +52,186.84 (+5.22% on 1,000,000 USDT start) |
| Realized / unrealized | +51,257.16 / +929.68 USDT |
| Commissions | 24,078.09 USDT |
| Max drawdown | 6,544.56 USDT (0.63%) |
| Profit factor | 3.44 |

**Caveat, stated plainly:** the sample random walk has positive drift by construction (see `TestData.RandomWalkBars`), so a long-only dip-buyer is flattered by this dataset. These figures prove the document runs end to end, sizes by risk, and exits as specified — they are not evidence of edge on real market data. The honest next step for a reviewer is to point `backtest.json` at a real BTCUSDT catalog and re-run; the strategy's claim to test there is narrower: that the ATR% calm filter improves drawdown versus the same z-score/RSI entry without it.
