# 0014 - Choppiness Index at window boundaries

Status: proposed

## Problem

CHOP divides the sum of true ranges by the high–low span of the same bars.
The span can be zero. A gap into the oldest bar can also make its true
range larger than the entire span.

## Decision

`ChoppinessIndex` (`CHOP`) takes at least two bars because the logarithm
of a period of one is zero. The first input after construction or reset
uses high minus low. Compute each later true range once against the preceding
close and keep it until its bar leaves the window.

After `period` bars a zero span or zero sum gives 0 with `IsInitialized` true.
Carrying forward the last reading would report movement from an expired bar.
A ratio at or below 1 gives 0. Within `1e-24` CHOP points of 100 the result
rounds to 100 to absorb decimal rounding.

Track the endpoints of each true range in the same exact accumulator used
by `RollingWindow`. If a sum or span exceeds `decimal`, factor out powers
of two before taking logarithms. The base cancels in the quotient, so the
logarithms can be evaluated in decimal arithmetic without converting prices
to binary floating point.

## Consequences

The preceding close affects true range only. Including it in the high–low
span would extend the window. Capping every result at 100 would hide gaps.
For example, with period 2 and single prices 10, 13, 12, the last two true
ranges are 3 and 1 over a span of 1. The ratio is 4 and CHOP is 200.
