# Changes from the first design

The settings, the controls and the six pass marks are as first written. These points were corrected while writing the
code, before any run.

| # | The design said | The code does | Why |
| --- | --- | --- | --- |
| 1 | On the first fill, send a sell stop | The stop is sent as reduce-only, and so is every other sale | The Engine reports a fill to the strategy before it updates the account balance. At that moment a cash account shows no coin, so its order check refuses a plain sell and the position would be left without a stop. A reduce-only order is checked against the position, which is already updated |
| 2 | Count false passes on the sample generator from the strategy's log lines | `tool calibrate` runs the same rule class over windows that share no move | The strategy only tests while it holds nothing, and its windows overlap by 41 of 42 moves, so its log lines are neither a full count nor separate trials. The mark, 4 % to 6 %, is unchanged |
| 3 | At the time limit, cancel the stop and sell at the next open | The same, and what a thin candle leaves over is offered again at every open, with the stop put back in between | The simulator lets one order take a tenth of a candle's volume, and an order for the open expires there. The rest would have stayed held with no stop |
| 4 | Sell at once if the fill is at or below the stop | The same, and also when the exchange refuses the stop | A stop above the market is refused on arrival. The position is not kept without one |
| 5 | `p > 0.05` stops the trade | The same comparison in whole orders with `decimal` | 50 of 1,000 must pass at exactly 0.05, whatever the last bit of a `double` says |
| 6 | The placebo uses one extra shuffle | The extra shuffle is drawn after the 999 | The room, and with it the stop and the size, is then the same as the real test's for that seed and candle. Only the decision differs |
| 7 | Test: one large fall repaired at once scores lower than the same steps with all falls bunched | The test uses ten equal falls, each repaired at once, against the same ten in a row | With only one large fall no order can avoid it, so every shuffle does at least as badly, everything ties and p is 1. The example as worded could not show the difference. A separate test pins that fact down |
| 8 | Average trade in units of starting risk | Risk is the filled size x signal close x drop, before fees; the profit is after fees | The design left the unit open. This is the 1 % the size was worked out from. It is smaller than 1 % of equity where the 50 % limit was the tighter one |
