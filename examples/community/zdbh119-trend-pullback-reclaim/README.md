# Trend pullback reclaim

Long-only BTCUSDT, 1-hour bars. Idea: only buy weakness inside strength.
Entry (all must hold): close above EMA(120) (uptrend); 48-bar z-score of close
between -2.0 and -0.8 (stretched pullback, not a falling knife); RSI(14) above
45 (already recovering). One position at a time, risk 1% of balance per trade,
notional capped at 25% of balance. Exit: stop 1.5 ATR below entry, target 2R,
stop trails to breakeven after +1R, 168-bar (7-day) time stop.

## Reproduce
From the repository root, with this directory copied to
`examples/community/zdbh119-trend-pullback-reclaim/`:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zdbh119-trend-pullback-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zdbh119-trend-pullback-reclaim/backtest.json --output ./reports
```

Data: deterministic synthetic catalog (seed and generator to be recorded with the
Engine result). `sim-result.json` in this directory is an independent Python
simulator run (seed 20261220, 20,000 synthetic hourly bars, 0.1% fee per side:
64 trades, 56.2% win rate, 100,000 -> 110,278 USDT, max drawdown 2,106 USDT).
It is NOT an Engine result; the Engine `result.json` replaces it before merge.
Synthetic data proves the rules execute end to end, not live-market edge.

AI disclosure: drafted with AI assistance; parameters and rules reviewed by hand.
