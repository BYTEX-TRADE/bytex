# Review notes

The earlier review covered the initial single-cycle implementation.
The [verification log](verification.md) records the revised engine tests.
The [simulation notes](evidence/summary.md) describe the separate Python
model and its limits.

## Why the guard changed

A BYTEX order can be filled at a quantity below the requested tier when
the engine trims the order before submission. In particular, starting
cash inventory and the strategy's net position are different quantities.
After the first historical buyback the account holds 9,810.31 USD1 and
the strategy ledger shows 189.69 net units sold. In a second synthetic
drop BYTEX trimmed the next 5,000-unit order to 189.69.

The revised guard remembers the requested exit, computes the outstanding
quantity from net sales and checks again every two primary bars. Recovery
can also follow a single tier. Both paths apply the cooldown from the
latest sell fill. The calculation relies on a dedicated starting balance.
It cannot guarantee the sale price, liquidity or a successful exit.

## Submission scope

The [community strategy guide](https://github.com/BYTEX-TRADE/bytex/blob/0cc833dadc17d5e616a2109f1c7f184541184ab8/examples/community/README.md)
describes the required files. The engine inputs, commands, assumptions
and results are in the README. The author disclosed AI assistance.
[PR #6381](https://github.com/BYTEX-TRADE/bytex/pull/6381) was opened
for the original entry. Only the organisers can confirm eligibility
and acceptance.
