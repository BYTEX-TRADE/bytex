# Squeeze release rejection

Community strategy submission for the DoraHacks hackathon, prepared and run
15 Dec 2026, submitted 16 Dec 2026 by ketong112.

## Idea

Long only. Bollinger bandwidth (upper - lower) / middle must stay at or
below 0.02 for 30 consecutive bars. Entry then needs a bullish pin bar
(body at most 0.4 of range, lower wick at least 0.5 of range) closing above
the Bollinger middle, ADX at or above 20, plus DI above minus DI, flat
position, cooldown gate open, daily loss gate open. The armed state is
sustained volatility compression; the trigger is rejection plus directional
pressure, not a level break, EMA cross, or support bounce.

The first draft used a bullish engulfing trigger and produced 0 orders on
the synthetic sample catalog. Sample bars open exactly at the previous
close, and the engulfing node requires strict body coverage, so it can
never fire on that data. Ablation without the engulfing condition gave
141 orders. The trigger was changed to pin bar, which is the version below.

## Exit and risk

Market buy only when flat, one position. Sizing riskPercent 0.5 percent of
balance to the stop, capped at 20 percent of balance notional. Stop is the
lower Bollinger band minus 0.5 ATR(14). Target 2R. Trail after 1R at 1 ATR
behind the close. Time stop 240 bars. Cooldown 60 bars after a losing
close. Daily loss gate 2 percent of free balance per UTC day. Starting
balances 1000000 USDT and 10 BTC, cash, netting, simulated venue,
ohlcPath bar execution, simulated venue default fees.

## Real run, 15 Dec 2026, commit a0e400c3438e29dd0839bca6b081491c097606b2

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ketong112-squeeze-release-rejection/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ketong112-squeeze-release-rejection/backtest.json --output ./reports
```

Validate: Squeeze release rejection: valid (0 warnings).
Backtest run twice, identical figures both runs; result.json files differed
only in run timestamps and elapsed seconds.

- Period 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z, 5000 iterations
- Orders 111, positions 23, closed 22, open 1
- Win rate 77.3 percent, winners 17, losers 5
- USDT total PnL 12197.13, realized 12759.43, unrealized -562.30
- Fees 9089.19 USDT, max drawdown 3234.90 USDT (0.32 percent)
- Ending balances 819361.30 USDT and 13.352261 BTC, because the open and
  closed long inventory is held in BTC

Dataset is the generated synthetic sample catalog, 5000 one minute SIM
BTCUSDT bars, deterministic seed 7 in the examples TestData source. It
proves mechanics and reproducibility, not real market performance.

## Files

strategy.json is the version 2.0 document. backtest.json is the runnable
config. result.json is copied from reports/squeeze-release-rejection/
result.json after the second run. SqueezeReleaseRejection.cs is the C sharp
form; it compiled clean on 15 Dec 2026 against Bytex.Core and
Bytex.Indicators in a scratch project, 0 warnings, 0 errors. Honest
differences in the C sharp form: fixed TradeSize 0.05 instead of risk
percent sizing, fixed daily loss limit 20000 USDT instead of percent of
free balance, and no trailing stop after 1R. Those differences are declared here; the strategy.json document is the
canonical form with the backtest result below.

Known CI risk: the required result.json can be picked up by a shipped
example test and fail CI on a correct submission. If that happens, name
the test on the PR instead of removing result.json.

AI declaration: AI assistance was used to prepare this strategy and
documentation. Every figure above comes from runs actually executed on 15 Dec 2026.
