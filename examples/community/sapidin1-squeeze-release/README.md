# Squeeze release with trend permission

A volatility-compression entry that refuses to trade compression alone. Most
squeeze strategies buy the first expansion bar and get chopped when the
expansion has no trend behind it; this one asks for three independent
permissions before it risks anything.

## Idea

1. **Compression**: Bollinger band width (20, 2σ) stays below 0.008 for at
   least 10 consecutive bars — the market is coiled, not merely quiet for a bar.
2. **Direction**: the close is above the band middle, so the coil is
   resolving upward, not downward.
3. **Trend permission**: ADX(14) above 25 with +DI leading −DI — a trend
   strong enough to carry a breakout exists.
4. **Momentum band**: RSI(14) between 55 and 70 — momentum is present but
   not yet exhausted.

All four must hold on the same bar. Any one failing means no trade.

## Market and timeframe

BTC/USDT, 1-minute bars in the submitted backtest (the seeded sample catalog
every example in this repository uses). The logic is timeframe-agnostic; the
width threshold is the parameter to retune per timeframe.

## Risk rules

- Position size: Fixed 0.1 BTC per trade — deliberately small: on 1-minute bars the fee on a risk-sized position eats the edge before the idea is tested.
- Stop: 1.5 × ATR(14) below the fill.
- Target: 2R. Trail moves the stop to breakeven after +1R.
- Time stop: 120 bars — a squeeze that has not paid in two hours of
  1-minute bars is closed rather than nursed.
- One position at a time (`onlyWhenFlat`), repeat entries allowed after a
  position closes.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sapidin1-squeeze-release/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sapidin1-squeeze-release/backtest.json --output ./reports
```

Data: the repository's seeded synthetic random walk (`write-sample-catalog`,
5,000 one-minute BTC/USDT bars), starting balances 1,000,000 USDT + 10 BTC,
default simulated fees/fills. The submitted `result.json` is the Engine output
of exactly this run; check fills, final balance, commissions and maximum
drawdown against it.

Honest note: a seeded random walk has no real squeeze/trend structure, so
this backtest proves the document runs and the risk machinery behaves — it is
not evidence of profitability on live markets.

## Submitted result (checkable figures)

8 positions (1 winner, 7 losers), 24 orders, fees 84.74 USDT, realized
−130.38 USDT on 1,000,000 USDT starting balance, max drawdown 135.47 USDT.
Fees exceed the gross loss: on this synthetic 1-minute series the idea does
not pay for its own trading costs, and the README says so rather than
hiding it. The gates do their job — without the cooldown and cross trigger
the same document took 61–75 positions and lost 7–13% to churn.
