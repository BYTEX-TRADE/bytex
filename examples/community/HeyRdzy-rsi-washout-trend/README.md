# RSI washout in an uptrend — HeyRdzy

Mean-reversion entries, but only inside a trend. Most RSI-dip strategies buy
every washout including the ones that are actually a collapse starting. This
one adds a slow-SMA trend filter so the dip has to happen while price still
holds above its trend, then protects the trade mechanically.

## Rules (1-minute bars, BTCUSDT)

- **Entry** (all true, flat only): RSI(14) < 35, close > SMA(100),
  cooldown clear. Market buy 0.25 BTC.
- **Exit** (`risk.exit`): stop at entry − 2×ATR(14), target +1.5%,
  stop moves to breakeven after +1R, time stop 240 bars.
- **Cooldown**: no entry for 30 bars after a losing close.

Parameters are document parameters (`washoutBelow`, `trendPeriod`, `size`,
`stopAtr`, `targetPercent`, `cooldownBars`) so a sweep can vary them without
editing the graph.

## Run it

Data: the deterministic synthetic sample catalog from the examples project
(`TestData.RandomWalkBars`, seed 7, start price 50,000, SIM BTCUSDT
1-minute bars, maker/taker fee 0.1%). Starting balance 100,000 USDT,
no parameter overrides. From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog \
  examples/community/HeyRdzy-rsi-washout-trend/catalog 20000
cd examples/community/HeyRdzy-rsi-washout-trend
dotnet run --project ../../../src/Bytex.Cli -- documents validate \
  --document strategy.json --catalog ./catalog
dotnet run --project ../../../src/Bytex.Cli -- backtest \
  --config backtest.json --output ./reports
```

The validator reports `valid (0 warnings)`. The backtest writes
`reports/heyrdzy-rsi-washout-trend/result.json`; the copy submitted here
as `result.json` is that engine output, unedited.

## Result (engine, synthetic data)

20,000 bars, 2025-01-01 to 2025-01-14 (UTC). Figures a reviewer can
check in `result.json`:

- Orders 95, positions 29 (28 closed, 1 open), win rate 35.7%
  (10 winners, 18 losers)
- USDT total PnL +256.05 on 100,000 start (+0.26%): realized +158.31,
  unrealized +97.74, commissions 1,053.78
- Max drawdown 529.75 USDT (0.53%), profit factor 1.15, expectancy 6.50

Honest read: fees ate most of the gross edge on 1-minute bars, and the
data is a seeded random walk, not a real market — this proves the
document runs end to end and the risk rules fire, not that the strategy
has edge. A real-catalog run is the obvious next step.
