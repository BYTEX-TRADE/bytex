# Regression channel snapback with fit-quality gate

Long-only mean reversion on 1-minute bars, as a version 2 strategy document
(`strategy.json`). The idea is not just "buy the lower band": a lower-band
reclaim means opposite things in a range and in a downtrend, so the entry is
gated on how well a straight line explains the last 240 closes.

## Logic

- **Channel**: `level.channel`, 240-bar linear regression of closes with
  bands at ±2 standard deviations (`lookback`, `bandK`).
- **Fit gate**: `ind.linreg` over the same 240 bars publishes `rSquared`.
  Entries require **R² < 0.35** (`r2Max`): the regression explains little of
  the variance, so the market is ranging and a snap back toward the midline
  is plausible. When R² is high the band is being walked by a real trend and
  the reclaim is skipped — that is the falling-knife case this gate exists
  to refuse.
- **Entry**: close crosses back above the lower band (`cond.cross`,
  bar-close confirmation) while the fit gate passes and the cooldown is
  clear. Market buy, long only, only when flat.
- **Sizing**: `riskPercent` 0.5% of balance risked to the stop
  (`riskPct`), hard-capped at 5% of balance notional. The cap matters: the
  stop sits close to entry, so uncapped risk sizing produces notionals whose
  0.1% fees dwarf the move being traded.
- **Exit** (`risk.exit`): stop anchored at the lower band minus 2 ATR(14)
  (`atrMult`); target at the channel midline level as of entry; stop trails
  to breakeven after 1R; 240-bar time stop.
- **Cooldown**: no new entry for 120 bars after any close, which keeps
  turnover (and therefore fees) down when price chops around the band.

Parameters are document parameters (`lookback`, `bandK`, `r2Max`, `atrMult`,
`riskPct`) and can be swept with `parameterOverrides`. The submitted values
were fixed before the reported run; an earlier 60-bar variant was tried on
the same synthetic data and was materially worse (-2.04%, fees alone
2,227 USDT), which is why the lookback is 240 and the notional cap is 5%.
That is disclosed rather than hidden: treat the parameters as
fee-awareness-driven, not as optimized on real market data.

## Backtest (submitted `result.json`)

Synthetic data only — no real-market claim is made. The catalog is the
Engine's sample generator: deterministic random-walk 1-minute BTCUSDT bars,
**seed 7** (the `TestData.RandomWalkBars` default), 20,000 bars from
2025-01-01T00:01Z, start price 50,000 USDT, SIM venue, 0.1% maker/taker
fees, OHLC-path bar execution, starting balance 100,000 USDT.

Engine commit: `0cc833d` (repository HEAD at submission).

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/chan2132026-channel-snapback-fitgate/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/chan2132026-channel-snapback-fitgate/backtest.json \
  --output ./reports/channel-snapback-fitgate
```

The validator reports the document valid with 0 warnings, with and without
the catalog. Rerunning the backtest reproduces the figures below; the
submitted `result.json` is the Engine output of exactly this configuration.

| Figure | Value |
| --- | --- |
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Orders / positions | 84 / 28 (all closed, all long) |
| Win rate | 39.3% (11 winners, 17 losers) |
| Final account value | 99,747.37 USDT (start 100,000 USDT) |
| Net PnL | -252.63 USDT (-0.25%) |
| Commissions | 279.71 USDT |
| Max drawdown | 301.89 USDT (0.30%) |
| Profit factor | 0.33 |
| Average duration | ~34 minutes |

## Honest reading

The result is **negative**, and that is the expected outcome on this data: a
seeded random walk has no mean reversion to harvest, so the strategy's gross
edge is roughly zero and the 0.1% fees decide the sign. What the run does
show is that the risk machinery behaves as designed — drawdown stays at
0.30% of balance across 28 trades, no position is left open, and the fit
gate plus cooldown keep turnover low enough that fees are 280 USDT rather
than the 2,227 USDT of the un-gated short-lookback variant. Whether the
R² gate separates ranging from trending regimes on real data is the open
question a reviewer with archived bars can test by pointing `backtest.json`
at a real catalog; nothing here should be read as evidence of profitability.
