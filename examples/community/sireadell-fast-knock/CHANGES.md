# Changes to the design before the code was fixed

Made while building and testing on written and made-up candles. No market data had been read.

- **Candles of 15 minutes instead of 5.** Nearly seven years of 5 minute candles on four coins make a result file too
  large to publish. The limit of 656 minutes falls between 645 and 660, so the rule loses nothing by it.
- **The stop is touched once and counts for all lots.** The design did not say what happens to a lot bought in the same
  candle as the stop, or to a stop filled in part. What is left is sold at the next open.
- **A random draw belongs to its ladder.** It depends on the seed, the coin, the ladder's start and the step, so another
  coin or a restart cannot shift it.
- **How often a step is too fast.** The design said about 1 step in 20. That is wrong: it is about 1 ladder in 20 for the
  first step. Only about half of all ladders are reached at all, so among filled steps it is about 1 in 10. The rule and
  the marks are the same; the sentence is corrected.
- **Mark 2 counts pulls that cancelled something.** A fast fourth step has nothing below it.
- **XRP has a tick of 0.00001 USDT**, the older and finer one, so that no early price is rounded.
