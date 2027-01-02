# Reference backtests

Each JSON file preserves a historical result for a shipped strategy, its initial
balances and a seeded series of 3,000 synthetic candles. The input data is
generated locally. The examples use adverse candle-close market fills.

## Engine 1.0.1

`ReferenceBacktestTests` checks the original expectations directly except for
the two cases below. In those cases it checks both the historical input and
expectation and the exact corrected result. The JSON files remain unchanged.

| Strategy | Historical fills | Current fills | Positions (closed) | Ending USDT | Realized P&L | Commissions | Max drawdown |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| breakout-retest | 313 | 571 | 9 (8) | 368.77791204 | 20850.32741258 | 16887.96299543 | 24438.95057544 |
| support-bounce | 69 | 73 | 32 (31) | 986573.13048690 | -1107.35951310 | 782.78626172 | 1113.13839810 |

Three corrections explain the changes.

- #1478 keeps fractional realized amounts through partial closes. Rounding
  each sale separately added 0.00000002 USDT to the historical breakout P&L.
- #2164 resets the hold counter on phase changes. Support entries require
  three qualifying closes in the active phase.
- #189 continues a triggered stop as a market order across candles when
  volume prevents an immediate full fill. This changes exit times and the
  opportunities for subsequent trades in both examples.

`ReferenceCorrectionTests` independently reconstructs cash, fees and realized
P&L from the fills. It checks the entry rule and stop fills against the bars.
Both runs must match the same ordered fills and orders, including timestamps
and the association of each execution with its order.

## Reviewing differences

Investigate the first differing market event or order before accepting a new
result. Keep the original inputs, reproduce the rule in isolation and check
that unrelated changes still fail. These synthetic bar examples complement
the simulator tests for tick matching, funding, liquidation and partial fills.
They do not measure performance on a real venue.
