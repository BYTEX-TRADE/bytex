# Changes to the first design

Everything here was decided before the rule was run on any market data. The limits in the pass marks are the ones first
written down.

1. **A run that lost money passes no mark that divides return by drawdown.** On made-up candles both the rule and a control
   lost money in one half. Below zero that figure turns around: the same loss with a deeper fall scores higher. This makes
   marks 2, 3 and 6 harder to pass, never easier.
2. **Every sale is reduce-only.** The design did not say so. Without it, the Engine refused the stop sent with the fill of
   a purchase, and the coins would have been bare until the next candle.
3. **The stop is made smaller for a partial sale, not cancelled.** The design cancelled it first. That would have left the
   coins that stay without a stop until the next open. It is cancelled only when everything goes.
4. **Purchases use at most 99 % of the free cash.** The rest is for the fee and a higher open.
5. **The gap between the rule's book and the account is split in two, not four.** Fees are counted from the fills. The band,
   the stops, the cool-off and the brake act on each other, so separate figures for them would be guesses.
6. **`promise` also compares the ledger with the candles.** The checker would otherwise trust the strategy's own reading of
   the daily moves.
