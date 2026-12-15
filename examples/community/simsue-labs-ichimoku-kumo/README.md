# Ichimoku cloud breakout — entry at the cloud top, exit at its bottom

`ind.ichimoku` is the one indicator in the engine's catalog that this set had not used yet. This document is the smallest honest thing to do with it: the cloud decides both ends of the trade, and nothing else does.

## Rules

- **Entry.** The close crosses **above** the cloud top, while the conversion line (9) is above the base line (26).
- **Exit.** The close crosses **below** the cloud bottom.
- **Brake.** A 480-bar wait after every close. No stop, no target, no trail.
- Market `SIM/BTCUSDT`, 1-minute bars, 5,000 bars, 10,000 USDT cash, 0.05 BTC per trade, market orders on the bar path.

The two edges of the cloud are not the same line, and that is the whole idea: entering at the top and leaving at the bottom holds a position across the cloud instead of closing it at the first touch of the entry line. Because the engine prices taker fees on every fill, the width of the cloud is a fee decision as much as a signal decision — which is what the sweep below measures.

## Runs

| run | rule | closed | win rate | net USDT | fees | gross before fees | max DD | Sharpe |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [49646579874](https://github.com/simsue-labs/ext-f-audit/actions/runs/49646579874) | exit at the cloud **top**, 60-bar cooldown | 35 | 5.7 % | −227.63 | 184.84 | −42.79 | 2.44 % | −5.67 |
| [49646156881](https://github.com/simsue-labs/ext-f-audit/actions/runs/49646156881) | exit at the cloud **bottom**, 60-bar cooldown | 28 | 28.6 % | −89.75 | 147.22 | +57.48 | 1.42 % | −1.46 |
| [49646583455](https://github.com/simsue-labs/ext-f-audit/actions/runs/49646583455) | exit at the cloud **bottom**, **480-bar** cooldown | 8 | 37.5 % | +6.68 | 42.24 | +48.92 | 0.42 % | 0.19 |
| committed run (below) | the document in this folder | 8 | 37.5 % | +6.68 | 42.24 | +48.92 | 0.42 % | 0.19 |

The committed run is the same parameters as the third row, run again on the final commit: [49646945320](https://github.com/simsue-labs/ext-f-audit/actions/runs/49646945320).

## What the three runs say

1. **The exit line is most of the outcome.** Moving the exit from the cloud bottom to the cloud top cuts the average hold from 46 minutes to 11 and the win rate from 28.6 % to 5.7 %: closed inside the cloud, every wobble around the entry line is an exit, and 35 round trips pay 184.84 USDT in fees to lose 42.79 before them.
2. **The entry was worth something.** With the bottom as the exit, the same entries are +57.48 before fees. The rule does not need to be fixed; the number of times it is allowed to act does.
3. **The re-entry delay is the lever.** Waiting 480 bars after a close takes 28 round trips down to 8, the fee bill from 147.22 to 42.24, the maximum drawdown from 1.42 % to 0.42 %, and turns −89.75 into +6.68.

## Limits, stated plainly

- +6.68 USDT on 10,000 is +0.07 % over 5,000 bars: that is one or two fills away from zero, and it is not evidence of an edge.
- The sample catalog is generated with a small upward drift, so a long-only rule that holds 59 minutes per trade is helped by the data it is measured on. A positive result here is a statement about the fee bill and the hold time, not about Ichimoku.
- 8 round trips cannot separate a good entry from a lucky one. What can be checked is the arithmetic: 42.24 of fees against 48.92 of gross is the entire margin.
- Only one instrument, one timeframe, one 5,000-bar sample.

`documents validate` → valid, 0 warnings. No credentials, no live venue, no spend: the run is a local backtest on the repository's own sample catalog.
