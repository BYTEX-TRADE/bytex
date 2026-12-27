# Held firm

When a large coin is sold hard and its partner does not follow, somebody is willing to take the other side of the selling in that partner. The guess is that this demand is still there over the next three days.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Partner falls | the other coin's 24-hour change is at least 2 standard deviations below its 720-hour average |
| Held firm | this coin's 24-hour change is no worse than 1 standard deviation below its own 720-hour average |

The BTC test trades BTC and reads ETH. The ETH test trades ETH and reads BTC.

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the entry. Exit: stop, or
72 hours after entry. No target. Size: 1 % of balance at risk to the stop, never more than 50 % of balance. 24 bars of
rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: the same partner fall, but this coin fell too (1 standard deviation or worse). Everything else is the same. Buy and hold on the same data.

Pass marks, all six needed, no tuning afterwards.

1. At least 30 closed BTC trades in both the rule and the control.
2. Average net result per BTC trade above zero.
3. That average beats the control by at least 0.25 percentage points.
4. On ETH, the average net result per trade is above zero and above the ETH control.
5. The rule beats the control per trade in 2020-2022 and in 2023-2025 separately (BTC).
6. Largest fall in equity no more than 15 % on both coins.
