# River EMA pullback

Most EMA entries chase the cross. This one does the opposite. It waits for an uptrend to already exist, lets price pull back toward the fast EMA, and only buys when the close climbs back above that line while still near it. If the pullback keeps going and the close stays under the slow EMA for a few bars, the trade is over and it gets out.

## Market and input

BTCUSDT on SIM, 1 minute bars, last price, provider series. The backtest here uses the sample catalog this repo generates itself, so anyone can rebuild the exact same data. No exchange account, no subscription.

## Entry

All of these on the same bar close:

- Slow EMA (100) slope over 20 bars is positive.
- Fast EMA (20) is above the slow EMA.
- Close is above the slow EMA.
- Close crosses back above the fast EMA. That is the pullback reclaim, the actual trigger.
- Close is within 0.15 percent of the fast EMA, so the entry is near the line and not chasing a bar that already ran.

## Exit

Close stays below the slow EMA for 5 bars in a row. One noisy bar under the line does not close the trade, five does. There is no take profit. The trend decides.

## Sizing and risk

Fixed 0.1 BTC per entry, one position at a time, `onlyWhenFlat` so it never stacks. Size does not grow after a loss. No averaging down. The worst case per trade is bounded by how far price falls during those 5 exit bars, which on 1 minute bars is small but not zero.

## Reproduce

Engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET SDK 10.0.405, Ubuntu 24.04 x86_64.

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hamsbolt-river-ema-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/hamsbolt-river-ema-pullback/backtest.json --output ./reports
```

Data: 5,000 seeded random walk minute bars from `write-sample-catalog`, seed 7, start price 50,000, starting 2025-01-01. Starting balances 1,000,000 USDT and 10 BTC, SIM cash account, netting, ohlcPath bar execution. Fees and fills are whatever the SIM venue applies, taker fills in the run I did.

## Result, and read this part honestly

From `result.json` in this folder, currency USDT:

- Orders 72, positions 36, all closed, win rate 22.2 percent (8 winners, 28 losers)
- Ending balance 999,851.99 USDT, PnL -148.01 USDT (-0.01 percent)
- Commissions 383.20 USDT, max drawdown 244.97 USDT
- Average winner 54.45, average loser -20.84, largest winner 154.81, largest loser -31.06

It loses a little on this data, and the fees are bigger than the loss. That is expected. A seeded random walk has no trend worth harvesting, so this run mostly proves the mechanics: entries only happen on pullback reclaims inside an uptrend, exits wait for the trend to actually break, and trade count stays low (36 positions over 5,000 bars, against 86 for the shipped EMA cross example on the same data). I am not claiming this makes money. On real trending data it may behave different, better or worse, and that test still needs doing.

An earlier version with faster EMAs (12/48) and a one bar exit churned through 102 positions and paid 2,713 USDT in fees. The slower EMAs and the 5 bar exit hold are there because of that run, not because they were tuned to win here.
