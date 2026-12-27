# Near miss low

A long-only hourly rule that buys when price falls towards an old low, stops just short of it and turns.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Old low | lowest low of the previous 120 bars, more than 24 bars old |
| Fresh approach | this bar's low is below every low of the previous 24 bars |
| Near miss | this bar's low is above the old low by more than 0 and at most 0.25 ATR(14) |
| Turn | close above the bar's typical price, which is the same as closing in the upper half of the bar |
| Entry | all true and flat: market buy at the close |
| Stop | old low less 0.5 ATR(14) |
| Target | 2 times the starting risk |
| Time stop | 24 bars |
| Size | 1 % of balance at risk to the stop, never more than 50 % of balance |

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fill price,
0.1 % fee per fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and
drawdown are the engine's own and do not include the further slippage).

Controls, with only the gap changed: **touched** (gap -0.25 to 0 ATR: reached the old low) and **further** (0.25 to 0.5 ATR:
turned well above it). Buy and hold on the same data.

Pass marks, all six needed, no tuning afterwards. R is a trade's net result divided by its starting risk.

1. At least 40 closed BTC trades in each arm.
2. Base arm: average R above zero.
3. Base arm beats both neighbours on average R and on the average price change 24 bars after the signal.
4. Marks 2 and 3 hold in 2020-2022 and in 2023-2025 separately.
5. Base arm's largest fall in equity under 15 %.
6. Mark 3 comes out the same way on ETHUSDT with no setting changed.
