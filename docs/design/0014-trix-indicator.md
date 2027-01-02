# 0014 TRIX indicator

## Decision

Add `Trix` to `Bytex.Indicators` and register it in `BuiltinIndicatorFactory`
as `TRIX`. It computes the percentage change between consecutive values of
three chained exponential moving averages.

## Rationale

All three stages start with the first input and receive every input, matching
the existing DEMA. The first result is available on input `period + 1`, so both
values being compared are from initialized averages. A zero previous value has
no defined percentage change, so the output is unavailable (zero and
`IsInitialized = false`), as in ROC.

## Consequences

The change adds a public class and a factory key. No existing API, event
ordering or money calculation changes. Strategy documents do not gain a node
for TRIX in this change.
