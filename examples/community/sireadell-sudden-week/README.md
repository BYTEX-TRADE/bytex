# Sudden week

Two weeks can lose the same amount. One slides all week, which looks like opinion changing. The other drops mostly in one day, which looks more like forced selling that ends. The guess is that only the second is worth buying.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Bad week | the 168-hour change is at least 1.5 standard deviations below its 2160-hour average |
| Sudden | the 24-hour change is at least 60 % as deep as the 168-hour change |

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the entry. Exit: stop, or
168 hours after entry. No target. Size: 1 % of balance at risk to the stop, never more than 50 % of balance. 24 bars of
rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: the same bad week, but the last day holds less than 60 % of the fall (a slow slide). Everything else is the same. Buy and hold on the same data.

Pass marks, all six needed, no tuning afterwards.

1. At least 30 closed BTC trades in both the rule and the control.
2. Average net result per BTC trade above zero.
3. That average beats the control by at least 0.25 percentage points.
4. On ETH, the average net result per trade is above zero and above the ETH control.
5. The rule beats the control per trade in 2020-2022 and in 2023-2025 separately (BTC).
6. Largest fall in equity no more than 15 % on both coins.
