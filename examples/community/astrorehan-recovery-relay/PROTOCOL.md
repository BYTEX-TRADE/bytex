# Recovery Relay study plan

Freeze before evaluating this rule after 2022 or retrieving the BNB/LTC transfer pair. BTC and ETH history over the full period is already familiar from other studies. This is a chronological test of a new rule on historical data.

## Development

On BTC and ETH from 2018 through December 2022 I explored a simplified full-fill model at 55% entry size with a 20% depth exit. I tried windows 28, 56, 84 and 112, budgets 0.5, 1, 1.5, 2 and 3, and three simultaneous-breakout preferences (larger accumulated shortfall, smaller shortfall or bigger breakout). I chose 112 observations with budget 1 for a favorable balance of return and drawdown, preferring the larger shortfall. I increased sizing to 60% to allow more participation. The approximate screen used the next observed bar, fractional quantities and unrounded costs. The engine and independent audit use executable lots and skip stale entries.

## Evaluation

Use each market's available hourly spot archive from January 2018 through November 2026, nominal open plus an hour. Only pairs of synchronous bars can trigger decisions. At a new 112-observation midnight high, enter one market with 60% of cash one hour later. Hold until the accumulated distance below its peak reaches one unit (100 percentage points across days), reset at every recovery, or a midnight drawdown reaches 20%. Do not switch in place. A fresh high while flat is required. See the frozen implementation for equality and missing-hour rules.

Start BTC/ETH with 100,000 USDT at 10 bp per fill. Reuse prior Profit Reserve archive hashes, tick and size steps, and the 10% bar volume cap. Run the BNB/LTC transfer on 10,000 USDT with 0.001 lots and 0.01 price ticks. All accounts start flat and close at the end. Use the first year after the split for the small saved example.

1. Historical comparison. Beat both the 694.948959% return and 31.515652% maximum drawdown of the prior BTC-only submission over the full period. More markets give the relay different opportunities. Show single-market controls.
2. Later period. Start flat in January 2023. Require positive return and smaller drawdown than the same two-asset entry with the accumulated exit disabled. Report ties as misses.
3. Transfer. Require a positive BNB/LTC return and a better return than the depth-only counterpart.
4. Stability. In 84 overlapping two-year BTC/ETH windows starting monthly during 2018–2024, does the accumulated exit lower drawdown against depth alone more than half the time? Count ties as misses. Use a separate full-fill model and report any participation exceptions.

Report every outcome. Check the same windows across three lookbacks (84,112,140), three budgets (0.5,1,1.5) plus depth alone, and two delays (1,6 hours). These correlated observations describe sensitivity. They are not independent statistical trials. Check 30 bp fees, slower fills, reversed feed delivery and year resets in the engine. No parameter replacement after observing outcomes.
