# 0014. Direction of percentage distance in strategy documents

Status — proposed

## Problem

A graph can compare a series with a negative reference, for example the signal
line of an oscillator. With a value of −1.99 and a reference of −2, the absolute
gap is +0.01. Dividing by the signed reference gives −0.5%, so an upper limit
of 0.3% accepts a value half a percent above the reference. With a value of
2.01 and a reference of 2, the same limit rejects it.

## Decision

Keep the direction of the gap in both units. For a nonzero reference, use
`(value - reference) / abs(reference) * 100` in percent mode. Retain the
existing zero-reference fallback. An unsigned distance would discard which
side of the reference the series is on.

## Consequences

Only percent readings against negative references change sign. A strategy
that intentionally needs a ratio to a signed denominator can use the
subtract and divide operations in `ind.math`, then multiply by 100.
