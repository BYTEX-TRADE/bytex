# EMA reclaim after RSI dip

Original community strategy for the DoraHacks Bytex hackathon (Community strategy track).
Drafted with AI assistance; validated and backtested on the Bytex engine as recorded below.
All figures are real output from my machine (Ubuntu 24.04, .NET SDK 10.0.100,
engine commit a0e400c3438e29dd0839bca6b081491c097606b2).

## Idea
Buy the first sign that a pullback is over, not the dip itself: the close must
reclaim the 50-bar EMA while RSI(14) is still below 48, i.e. momentum has not
fully recovered yet, so the entry is early in the recovery leg rather than
chasing strength. Long only, one position at a time, 1-minute BTCUSDT (SIM).

## Rules
- Entry (bar close): close crosses above EMA(50) AND RSI(14) < 48 AND flat.
- Stop: 40-bar range low (excluding current bar) minus 0.5 × ATR(14).
- Target: 2R. Trail: stop to breakeven after +1R.
- Sizing: riskPercent 0.5% of balance to the stop, capped at 10% of balance notional.
- Parameters: emaPeriod 50, rsiCap 48, lookback 40, atrMult 0.5, riskPct 0.5.

## Reproduce (from repo root)
```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Amorazz99-ema-reclaim-rsi-dip/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Amorazz99-ema-reclaim-rsi-dip/backtest.json --output ./reports
```
Catalog: deterministic sample catalog (`write-sample-catalog ./catalog 20000`),
instrument bx-market:v2/SIM/BTCUSDT, 20,000 minute bars,
period 2025-01-01T00:01Z → 2025-01-14T21:20Z. Engine commit: a0e400c.
Starting balance 100,000 USDT, 0 BTC. `result.json` next to this README is the
engine output of exactly this run (`reports/ema-reclaim-rsi-dip/result.json`).

## Results (engine, sample catalog)
- Validate: `EMA reclaim after RSI dip: valid (0 warnings)`
- Orders: 210 · Positions: 70 (closed 70, open 0) · Win rate: 38.6% (27 winners, 43 losers)
- USDT: start 100,000.00 → end 99,828.69 · PnL −171.31 (−0.17%), all realized
- Fees: 1,397.93 USDT · Max drawdown: 540.63 USDT (0.54%)
- Profit factor: 0.90 · Sharpe: −1.43 · Sortino: −2.00 · Expectancy: −2.45 USDT

Honest read: on this synthetic sample the strategy loses slightly, and fees
(1,397.93 USDT) are much larger than the net loss — gross edge before fees is
positive but not enough to cover 0.1%-style taker costs at this trade frequency.
No profitability claim; this is a reproducible example, not financial advice.

## Reference mirror (Python, synthetic data — not the submission evidence)
An independent Python mirror of the same rules on 20,000 seeded synthetic bars
(seed 42, 0.1% fees): 44 positions, win rate 25.0%, 100,000 → 99,139.30 USDT
(−0.86%), fees 876.70, max drawdown 1,017.70, profit factor 0.612.
Different data generator than the engine sample catalog, so figures differ;
both agree the strategy is fee-bound on random-walk data.
