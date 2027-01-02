# Changes to the first design

Everything here was decided before the rule was run on any data. The pass marks are the ones first written down.

## Corrections to the arithmetic

1. **The movement a trade "uses" was one leg short.** The design stopped counting at the last close before the exit. The
   identity (average movement = stop distance x target distance) needs the leg from that close to the exit price as well.
   The strategy still cannot see that leg, and does not need it to decide. `check` now adds it.
2. **"Exactly A x B" needs an exit exactly at the stop or the target.** With exits at closes, or across gaps, a trade
   leaves beyond the barrier and the average is higher. For mark 4 we expect about 6 % above the budget from this. The
   10 % allowed by the mark was not widened.
3. **Checking the price hourly is not a source of error.** The design left this open. The changes of a trendless price
   are uncorrelated, so the identity holds for any spacing of the looks. There is a test for it.
4. **One of the design's three warning signs was wrong.** It said that trades using about one budget on real data would
   show that the entry finds no trend. With the target twice as far as the stop, a slight trend leaves the average
   movement almost unchanged: 2.05 against 2.00, in units of the squared stop distance, for a trend that lifts the share
   of targets from 33 % to 40 %. The sign was dropped. It was never a pass mark. The share of trades that reach the
   target is reported instead, through the exits by reason.

## Corrections to the rules

1. **A crash could count as a new high.** When a single candle uses the whole budget, the design's look-back held no
   closes at all, and a close is above every one of none. The look-back now also includes the close from which its oldest
   change started. The rule is unchanged in every other respect.
2. **The stop is no longer cancelled when a trade is overdue.** The design cancelled both exits and then sold. But the
   venue may fill only part of that sale, which would leave the rest with no stop. Now only the target is cancelled. The
   stop stays until nothing is held, and what is left of the sale is sent again at each close.
3. **The strategy links the stop and the target itself.** The Engine links orders only as part of a bracket, and a
   bracket cannot be entered with an order for the next open. So when one exit has closed the trade, the strategy cancels
   the other. Both are reduce-only.
4. **Exits are placed on every fill of the entry, for what is held.** The design waited for the first close to do it. An
   order for the open drops its unfilled part at that open, so there is normally one fill and nothing to wait for.

## How mark 4 is run

The design asked for "driftless generated closes" and gave no distances. The Engine's generator makes candles about a
tenth the size of real hourly ones. At 8 % and 16 % one trade would last some 38,000 candles. The mark is therefore run
with 0.8 % and 1.6 %. A candle is then about 7 % of the stop distance. On a market that moves 3.5 % a day, an hourly
candle is about 9 % of an 8 % stop.
