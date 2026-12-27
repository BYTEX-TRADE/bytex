# Calm after the crash

Buying in the middle of a crash means buying while forced sellers may still be active. The guess is that once the hourly swings shrink back to normal the forced part is over, and what is left of the discount is safer to take.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Hard fall | the 240-hour change is at least 1.5 standard deviations below its 2160-hour average |
| Calm again | ATR(24) crosses below ATR(168) |

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the entry. Exit: stop, or
168 hours after entry. No target. Size: 1 % of balance at risk to the stop, never more than 50 % of balance. 24 bars of
rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: the same hard fall, bought while swings are still large (ATR(24) above ATR(168)). Everything else is the same. Buy and hold on the same data.

Pass marks, all six needed, no tuning afterwards.

1. At least 30 closed BTC trades in both the rule and the control.
2. Average net result per BTC trade above zero.
3. That average beats the control by at least 0.25 percentage points.
4. On ETH, the average net result per trade is above zero and above the ETH control.
5. The rule beats the control per trade in 2020-2022 and in 2023-2025 separately (BTC).
6. Largest fall in equity no more than 15 % on both coins.
