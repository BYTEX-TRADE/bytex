# CCI reversion in a quiet regime

Long-only mean-reversion strategy document (Engine V2 JSON).

## Idea
CCI(20) crossing back above -100 marks an oversold snap-back starting. Two
filters keep it out of the situations where mean reversion gets run over:
ADX(14) must be below 25 (no strong trend), and price must still be above
EMA(50) (the dip is inside an intact uptrend, not a breakdown). Exit when
CCI crosses above +100 (reversion complete) or back below -150 (reversion
failed). One position at a time (`onlyWhenFlat`), fixed 0.1 BTC size.

Note on thresholds: `cond.cross` compares two series, so the CCI thresholds
are expressed with `ind.math` shifts against a zero series
(CCI+100 crossing 0 is CCI crossing -100, etc.).

## Market / timeframe
SIM BTCUSDT, 1-minute provider bars, from the synthetic sample catalog
(5,000 bars, 2025-01-01 to 2025-01-04). Retarget `instruments[0].marketKey`
for a real venue.

## Reproduce
From the repository root, with this directory copied to
`examples/community/<github-handle>-cci-adx-reversion/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/<github-handle>-cci-adx-reversion/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/<github-handle>-cci-adx-reversion/strategy.json
cd examples/community/<github-handle>-cci-adx-reversion
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

## Result (result.json, run 2026-12-25, commit 0cc833d)
- Orders 94, positions 47 (all closed), win rate 0.0%
- USDT 1,000,000.00 -> 999,292.786203, PnL -707.213797 (-0.07%)
- Fees 502.528797 USDT, max drawdown 707.213797 USDT (0.07%)

Honest read: on 1-minute synthetic bars the moves are smaller than the
round-trip fees, so every trade lost after costs. The entry/exit logic and
risk caps work as designed; the timeframe is wrong for it. It is submitted
as a reproducible, risk-capped template to retarget to slower bars, not as
a profitable system. AI tools were used to draft it; it was validated and
backtested locally before submission.
