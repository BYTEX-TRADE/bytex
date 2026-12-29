# Protocol: written before the first engine backtest

## What had already been looked at

A quick study of BTC/USDT and ETH/USDT hourly prices, January 2019 to November 2026, came first. It compared returns
around the monthly expiry with returns around ordinary Fridays, in two halves. It also tried two other ideas, buying the
turn of the month and buying after the expiry. Both worked in 2019-2022 and failed in 2023-2026, so they were dropped.
The 48 hours before the expiry were weaker than ordinary Fridays on both coins in both halves, so that one was kept.

**So BTC and ETH are not unseen data, and this idea is the survivor of three.** The honest test is on coins whose
returns around the expiry had not been looked at: BNB, XRP, LTC, ADA and TRX.

## Fixed rules

- Hourly spot candles from Binance, September 2018 to November 2026. Trading starts on 1 January 2019.
- Hold the coin while the last daily close is above the average of the last 100 daily closes.
- Hold cash from 48 hours before 08:00 UTC on the last Friday of the month until that moment.
- 95 % of cash per purchase, 10,000 USDT at the start, 0.1 % fee per fill, filled at the next hour's open.

100 days and 48 hours are round numbers. Neither was chosen by comparing results in the engine.

## Comparisons

- **Plain:** the same rule with the calendar switched off.
- **Decoys:** the same 48 hours moved 1 to 27 days earlier. If stepping aside before the expiry matters, the real window
  should beat windows of the same length on other days. Day 1 overlaps half of the real window.

## Pass marks

1. BTC: expiry version ends above plain in 2019-2022 **and** in 2023-2026, run separately.
2. BTC: the real window ranks in the top 3 of 28 (itself and 27 decoys) by final balance.
3. Unseen coins: the expiry version ends above plain on at least 4 of 5.
4. Unseen coins: averaged over the five, the real window's advantage over plain ranks in the top 3 of 28.

Marks 3 and 4 are the ones that count. Whatever comes out is published.

## Sensitivity, BTC only, reported whole

Trend of 50 and 200 days; window of 24 and 72 hours. These do not change the submitted settings.
