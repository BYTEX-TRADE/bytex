# 0014 — Choppiness Index update semantics

CHOP compares the sum of true ranges with the high–low span of the current
window. The factory defaults to 14 inputs and accepts periods of at least two.
Before the window fills, the value is zero and the indicator is uninitialized.
A flat window is initialized with value zero. A previous close outside the
current window can raise CHOP above 100. `UpdateRaw` treats an input as its
high, low and close. Inverted bars are rejected before changing the window.

Integer arithmetic is used when all three prices fit a six-decimal grid and
the period-dependent range sum fits a signed 64-bit integer. The alternative
would be to use decimal arithmetic for every input. A first incompatible bar
selects decimal arithmetic immediately. A later incompatible bar replays only
the retained window, using the close immediately before it to preserve its
first true range. The decimal path remains active until reset. Both paths
retain a period-sized window and ordered extrema, so a steady update does not
need to scan the full window.
