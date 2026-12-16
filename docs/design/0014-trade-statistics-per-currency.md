# 0014 - Trade statistics per settlement currency

Status — proposed

## Problem

Closing a linear contract for 10 USDT and an inverse contract for 0.00004 BTC
produced an average winner of 5.00002. Those amounts have different units.
The run has no agreed conversion rate to combine them.

## Decision

Expose trade statistics for each settlement currency on
`CurrencyStatistics.Trades`. Preserve the run's counts, win rate, return and
duration. When closed trades have multiple settlement currencies, use zero
for the four aggregate winner and loser amounts. Consumers should read the
per-currency values in that case. This retains the decimal types of the
existing positional record. A nullable result would require an API change
for callers that use its constructor or deconstruct the record.

Each entry of `currencies` includes a `trades` object in the same shape as
the aggregate. This is an additive JSON field even in single-currency
reports, where the existing aggregate values stay unchanged. The
tearsheet labels each amount with its currency when more
than one currency has closed positions.
