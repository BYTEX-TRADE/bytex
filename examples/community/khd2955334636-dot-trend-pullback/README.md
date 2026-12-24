# Trend pullback reclaim

Long-only community strategy for the DoraHacks Bytex hackathon (Community strategy track).

## Idea

Most trend entries chase strength. This one waits for the opposite moment inside a trend that is already established: a pullback deep enough to reset momentum, followed by price reclaiming its fast average. The trend filter keeps it out of ranges, the RSI band keeps it out of both panic and euphoria, and the reclaim cross is the trigger — no entry while price is still falling.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` in the submitted document (retarget the `marketKey` to trade it elsewhere)
- Input: 1-minute bars, evaluated on bar close
- Direction: long only, one position at a time (`onlyWhenFlat`)

## Entry (all four must hold on the same bar close)

1. **Uptrend**: EMA(20) above EMA(50).
2. **Trend strength**: ADX(14) at least 20 — ranging markets are skipped even if the EMAs happen to be stacked.
3. **Momentum reset**: RSI(14) between 40 and 62 — the pullback cooled momentum without breaking it, and the entry is not chasing an overbought print.
4. **Reclaim**: the close crosses back above EMA(20).

## Exit and risk

- Position size: 0.5% of balance at risk, measured against the stop distance.
- Stop: under EMA(50) by a 1.5 × ATR(14) buffer — if the slow average breaks, the trend premise is gone.
- Target: 2.5R.
- Trail: stop moves to breakeven after +1R.
- Time stop: 240 bars.

All thresholds are document parameters (`fastEma`, `slowEma`, `adxFloor`, `rsiLow`, `rsiHigh`, `atrMult`, `riskPct`) so a reviewer can sweep them without editing the graph.

## Reproduce

Engine commit `a0e400c` (Hackathon (#2)), .NET SDK 10.0.405, Linux x86_64. The backtest runs on the engine's deterministic synthetic sample catalog — generated data, not market data — so the figures prove the document validates, trades, and respects its risk rules end to end; they are not a claim about live profitability. The sample series trends hard, which flatters any long trend strategy, and fees are reported as charged by the simulator.

```sh
# from the repository root, with this directory under examples/community/
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/khd2955334636-dot-trend-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/khd2955334636-dot-trend-pullback/backtest.json \
  --output ./reports
```

`backtest.json` starts a cash account with 100,000 USDT, no BTC. `result.json` is the engine's own output from that run.

## Result (synthetic 20,000 one-minute bars, 2025-01-01 to 2025-01-14)

| Figure | Value |
| --- | --- |
| Orders | 304 |
| Positions | 79 (78 closed, 1 open at the end) |
| Win rate | 73.1% (57 winners, 21 losers) |
| Total PnL | +25,675.83 USDT (+25.68%), realized +25,364.99, unrealized +310.84 |
| Fees | 17,748.05 USDT |
| Max drawdown | 2,722.14 USDT (2.54%) |
| Profit factor | 3.28 |
| Ending balances | 503.01 USDT + 1.32 BTC (open position) |

Validation: `Trend pullback reclaim: valid (0 warnings)`.

AI disclosure: this strategy document, README and backtest configuration were drafted with AI assistance (Muse); every number above is from an actual local run of the commands shown, checked against the engine output.
