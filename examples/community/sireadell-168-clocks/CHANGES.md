# Changes from the first design

The design was written before any code and before any run. These are the places where the code differs from it, and why.
No pass mark was changed, and no setting was chosen by looking at a result.

| # | The design said | The code does | Why |
| --- | --- | --- | --- |
| 1 | A close at or under the stop level is handled last, after rebalancing | It is checked first | Otherwise a buy order could be sent at the very close that is already under the stop |
| 2 | The stop is measured from the best close of the last 168 hours | The same, but the count starts again while nothing is held | After a stop hit the old high stays in the window for up to a week. Every new purchase would be under its own stop at once, sold at the next open, and the votes cleared again: fees for nothing |
| 3 | Take the stop off before a sale | Cut the stop to the coin that will be left, then sell | The holding shrinks in many small steps. Taking the whole stop off for each would leave all the coin without a stop for an hour every time |
| 4 | `hold` was not told what to do about the stop | `hold` has no stop | Its weight is always 1, so a stopped holding would be bought back at the next open. A stop would only add fees to the control |
| 5 | Even and odd half teams are named in the marks but had no setting | `mode` = `team` with `teams` and `clock` | Mark 2 cannot be run without it. `ensemble` is one team, `single` is 168 teams of one |
| 6 | Percentile, median and yearly return were not defined | Defined in the README and in `tool/Marks.cs` | Fixed now, so they cannot be picked after the figures are known |
| 7 | Mark 2 compares two half teams only | Mark 2 is unchanged, and a second table is reported beside it: the spread of 24 teams of 7 clocks and of 7 teams of 24 | One pair is one draw. If final equity were spread like a bell curve, two clocks picked at random with no averaging at all would pass mark 2 about 44 % of the time. The extra table shows whether the spread really shrinks as teams grow. It is not a mark |
| 8 | A stop hit clears the votes | It clears them when the stop fills; the clock of that same candle may then vote at its close | The stop fills inside the candle and the vote is taken at its end, so this is the order in which they happen |

## The citation

The design named Hoffstein from memory, with authors it was not sure of. Checked on 24 December 2026: the paper is
"Rebalance Timing Luck: The Difference Between Hired and Fired" by Corey Hoffstein, Justin Sibears and Nathan Faber,
October 2018 (SSRN abstract 3319045, as listed by CXO Advisory). The README cites it with those authors. The
design's version of the author list was wrong and is not used. No journal is named, because none was confirmed.

## Set here and not confirmed

- The ETH/USDT lot is set to 0.0001 ETH in `tool/Binance.cs`. It was not checked against the exchange's current filter.
  Its effect is that the archive's volumes and the order sizes are rounded down to that lot.
