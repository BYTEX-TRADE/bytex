# Signal-quality pullback PO — persistence and economic opportunity

A long-only, finite-horizon strategy document for the BYTEX v2 engine. The innovation is an explicit separation of **signal quality, remaining economic opportunity and stop-risk budget**. Every signal uses a completed one-minute SIM BTCUSDT bar; no plugin, key, external account or live execution is involved.

## 1. Entry logic

Let C be the completed close, L and M the lower and middle 30-bar Bollinger bands, E the EMA(100), and A the ATR(14). The base event is C crossing above L with C>E, ADX(14)<25 and relative band width in (0.004,0.03). V4 also requires three independent confirmations:

- The last completed close advances: C_t > C_(t-1). This removes crossings caused only by a falling band.
- The 25-bar displacement of the slow EMA is at least 0.8 ATR: (E_t − E_(t−25))/A_t ≥ 0.8. The normalization permits the same dimensionless threshold across volatility levels.
- The remaining distance to the mean exceeds round-trip fee reserve plus 0.15 ATR: M_t − C_t > 0.002 C_t + 0.15 A_t. This avoids a late entry with little room left.

The modeled gross target is 1.8×2.5A and must be at least 40 bp of price, against a 20 bp round-trip fee reserve.

## 2. Risk and execution

For available quote balance B, estimated quantity is min(0.04 B/C, 0.00035 B/(2.5A+0.002C)) before engine rounding, leaving a 4% estimated entry exposure cap and a 0.035% stop-and-fee budget. The engine places its stop 2.5 ATR from actual fill and takes profit at 1.8 R, or exits after 45 bars. A loss triggers 12 completed bars of cooldown; a 0.12% UTC-day realized-loss gate blocks new entries. One long position at a time, no leverage, shorts or averaging down. Actual fill prices, slippage and gaps can exceed estimated risk; the day gate acts on realized loss rather than floating loss.

## 3. Reproduce the submitted result

Engine commit: `3019939dab7045b6fc9102ba1a93f1e6407f760e`; .NET 10.0.405. Place this directory under `examples/community/a1846147330-tech-regime-band-reentry/` in the repository. From the root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog/bytex-regime-reentry 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/a1846147330-tech-regime-band-reentry/strategy.json --catalog ./catalog/bytex-regime-reentry
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/a1846147330-tech-regime-band-reentry/backtest.json --output ./reports/final-v4
```

Official synthetic generator: 5,000 one-minute BTCUSDT bars, seed 7, price 50,000, from 2025-01-01 UTC. Initial simulated cash 100,000 USDT. Instrument maker/taker fees 0.001 per fill, default OHLC path, zero explicit slippage probability. No external data.

Validator: 0 warnings. The included engine-generated `result.json` records 5,000 iterations, 1 closed position, 0 open positions, 0 faulted strategies, ending simulated balance 100,020.08665228 USDT, net +20.08665228, fees 8.02999184 and drawdown 8.54770207 USDT (0.00855%). Exact orders, positions, fills, currency statistics and equity curves reproduced across two runs. One trade cannot establish a reliable win rate.

## 4. Evidence beyond a single sample

The development stage evaluated seven signal structures across 20 earlier paths (140 additional runs). Every variant missed the strict positive-drift retention gate initially; PO was the strongest mean-P&L challenger, but retained 78.3% of V3 positive-drift mean versus the required 80%. The test decision was documented before viewing new results: freeze PO and V3, and independently test 30 new paths (5 seeds in each of six regimes) with both standard costs and stressed costs. No post-holdout parameter tuning.

| Locked comparison (simulated) | V3 | V4 |
|---|---:|---:|
| Normal cost mean P&L (USDT) | −26.08 | −5.73 |
| Normal cost mean max DD (%) | 0.06499 | 0.04115 |
| Normal cost closed positions | 106 | 60 |
| Stressed cost mean P&L (USDT) | −29.77 | −10.62 |
| Stressed cost mean max DD (%) | 0.06370 | 0.03821 |
| Stressed cost closed positions | 105 | 50 |

Normal cost: 10 bp/fill; stress: 15 bp/fill + 50% simulated one-tick slippage with matching fee reserve/target floor. Identical paths, capital, risk budget, costs and cap for both versions. Mean P&L improved by 20.34 and 19.15 simulated USDT; 5,000 stratified paired bootstrap draws gave descriptive 95% intervals [10.20,31.92] and [5.95,32.87]. Both arms still have negative mean P&L, so the evidence supports improved selection and risk under these simulated scenarios, not real-market profitability.

We audited 110 V4 filled long entry orders across both locked cost blocks: all have corresponding protective stops, maximum estimated allocation 3.999999%, actual fill fraction 4.002769%, modeled stop plus fee reserve 0.03500022% (rounded). Across 262 additional engine runs no strategy fault or open position remained. All seeds/configurations and the data generator are available in the review bundle. The locked promotion gate was passed; the final strategy was not changed after the test.

AI-assisted development: strategy, diagnostics and report prepared with AI assistance. The entrant must personally reproduce the simulation and verify the result before submitting.
