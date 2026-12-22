# 0014 - Choppiness Index

**Proposed**

A strategy can register `ChoppinessIndex` directly or create `CHOP` through
`BuiltinIndicatorFactory`. The lookback defaults to 14. A period of one
would divide by log(1), so the minimum is two.

## Decision

Keep each bar's true range as measured on arrival. Recomputing the oldest
bar from its high and low alone would silently drop its incoming gap.
For example, three successive raw prices of 5, 7 and 6 give true ranges
of 0, 2 and 1. At period two the last window has span 1 and path 3,
so its value is about 158.496. Clamping at 100 would lose that information.

The result stays zero until the window fills. A full window of identical
prices is initialized and returns zero even if its first bar has a gap.
Callers can distinguish warm-up from a flat window using `IsInitialized`.

The ring keeps N entries. Each update replaces one true range and scans
the current highs and lows for the span. Reusing the engine's fixed units
keeps the path exact through evictions, even if its sum exceeds decimal
capacity. Only the dimensionless ratio goes to the logarithm.
