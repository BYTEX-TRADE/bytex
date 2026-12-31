# 0014 - Triple exponential moving average

Status: proposed

## Decision

Add `TripleExponentialMovingAverage(period, priceType)` to the public indicator
API, `TEMA` to the built-in factory, and `ind.tema` to the document catalog.
Its output is a price: `3 * EMA1 - 3 * EMA2 + EMA3`, where each EMA consumes
the preceding stage on every input.

All three stages use the existing EMA first-value seed. Readiness begins on
input `period`, matching DEMA; waiting for each stage to warm up before feeding
the next would introduce a different seed and warmup contract. Reset clears
all three stages, the output, count, and readiness flags.

The final weighted sum uses the existing exact accumulator so intermediate
overflow or rounding does not lose cancellation. Each EMA retains its existing
decimal rounding behavior. A final result outside decimal range throws
`OverflowException`; callers should reset before reusing the indicator after
an overflow because its internal averages have already advanced.
