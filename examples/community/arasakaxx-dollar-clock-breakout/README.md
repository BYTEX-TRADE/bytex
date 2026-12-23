# Dollar-clock breakout (draft: pre-registration, written before any tuning or holdout run)

One breakout rule on two clocks built from one trade stream: value bars (a bar closes every fixed amount of USDT traded) and
hourly bars. The only difference between the two documents is the bar definition.

## Fixed before any formal result

- **Hypothesis.** On BTCUSDT spot the same breakout rule has a higher profit factor on value bars than on hourly bars.
- **Data.** Binance archive, BTCUSDT spot, 3-minute monthly klines turned into derived prints (one per kline: close time, close
  price, base volume). Not tick data. `prints.csv` SHA-256 `f081cf69d8212175b085685be06d776b6ca34e3b247fc3af0955388be4043f90`.
- **Periods.** Tuning 2024-06-01 to 2026-05-31. Holdout 2026-06-01 to 2026-11-30.
- **Value-bar step.** 83,000,000 USDT: the tuning period's traded value divided by 24 bars a day, to the nearest million.
- **Rule.** Buy at the close of a bar that closes above the highest high of the previous N bars. Protective stop at the lowest
  low of the previous K bars, no offset. Sell when a bar closes below the lowest low of the previous K bars. Long only, one position.
- **Size.** 1% of the free balance at risk between signal close and stop, never more than 50% of the free balance.
- **Costs.** 0.1% per fill. No slippage model.
- **Grid.** N in 20, 40, 55 and K in 10, 20, tuning period only, both clocks.
- **Selection, per clock.** For each cell take the mean profit factor of the cell and its grid neighbours (adjacent N at the same
  K, the other K at the same N). The highest mean wins; ties go to the smaller N, then the smaller K.
- **Pass mark.** Holdout, selected cells: mean difference in daily P&L (value minus hourly, marks at 00:00 UTC), moving-block
  bootstrap 95% interval, 7-day blocks, 10,000 resamples, seed 20261224. "Different" only if the interval excludes 0,
  otherwise "inconclusive". Open positions are valued at every print, because on trade-only data the Engine's own curve values
  them at the last closed bar, which is a different moment for each clock. The interval from the Engine's curve is printed too.
- **Holdout.** Run once for the two selected cells. The other cells follow afterwards and are labelled secondary.
- **Not completely unseen.** While checking that the Engine could do this at all, October 2026 was run once with N=20, K=10 on
  1-, 3- and 5-minute prints for both clocks. All six lost between 4.7% and 6.5%.

## Selected on the tuning period (holdout not run yet)

Value clock N=20, K=20. Hourly clock N=40, K=20. All 12 tuning runs lost money (`grid-summary.csv`).
