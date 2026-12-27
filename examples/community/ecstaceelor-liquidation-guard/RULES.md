# Liquidation Guard: rules fixed before any backtest

People who buy with borrowed money often lose everything in a single crash, even when the coin later recovers, because the exchange closes the whole position at the worst moment. Liquidation Guard sells a part of the position each time that moment gets too near, so that what is left can survive.

This file was committed before the first run. No backtest or return of these trades was looked at while writing it. The author does know the broad history of the period, for example the crashes of March 2020, May 2021, November 2022 and October 2025.

## The trade being protected

- Start with 10,000 USDT and buy a perpetual contract worth three times the account (3x). The whole account is the margin.
- Hold for 90 days, then close.

## The guard

Two numbers are worked out at the end of every hour:

- **Distance:** how far the price would have to fall, in percent, before the exchange closes the position.
- **Normal day:** the average gap between the highest and lowest price of a day, in percent, over the last 20 full days.

**If the distance is less than four normal days, sell a quarter of what is left.** Check again an hour later.

So the guard acts early in a wild market and late in a calm one. It never buys back during a trade. If the market is already wild on the first day, the first sales come at once.

## What it is compared with

1. **Doing nothing:** the same trade without the guard.
2. **A plain stop:** sell everything at the moment the guard would make its first sale.
3. **No borrowing:** the same trade at 1x.

## How it is tested

- **Many starting days, not one.** A new trade starts on the 1st of every month: BTC and ETH from February 2020 to September 2026 (80 trades each) and SOL from November 2020 to September 2026 (71 trades). That is 231 trades for each method. They overlap in time, so they are not 231 independent tests.
- **One long run,** submitted as `backtest.json`: BTC from February 2020 to November 2026. Every 90 days the trade is closed and opened again at 3x of whatever is left.
- One-hour candles and the funding rates that were really charged, from Binance's public futures archive.
- 0.05% fee on every fill, plus the Engine's own candle-close slippage. An order takes at most a tenth of an hour's volume.
- The exchange closes the position when the account falls below 1% of the position's value. The Engine checks this inside every hour, at the hour's high and low, while the guard acts only when an hour has ended. A crash within one hour can therefore beat it.
- The Engine charges no extra fee for a liquidation. Real exchanges do, so this is kind to doing nothing.

## What would count as success

**Main claim.** Over the 231 trades, both must hold:

- the guard is liquidated in at most a quarter as many trades as doing nothing, and
- it leaves at least as much money on average as the plain stop.

**Second question, no prediction:** what does the protection cost? This is the average and the middle amount of money left with the guard, against doing nothing and against no borrowing.

All of it is published either way. The main result uses the settings above even if others turn out better. The other settings that will be run, all of them reported: three and five normal days, selling a tenth or half each time, and starting at 2x, 5x and 10x.
