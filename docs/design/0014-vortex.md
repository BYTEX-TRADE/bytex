# 0014 - Vortex transition windows

Status: proposed

## Problem

Both Vortex lines compare adjacent bars. Counting the first bar as a move
would invent a previous low, high and close. Averaging individual ratios
would give a tiny range the same weight as a large one.

## Decision

Expose `VortexIndicator(period = 14)` through `VORTEX`. Seed with one bar.
After N transitions, report `Plus` and `Minus` as ratios of sums. A zero
total range gives two zeros. Use `IsInitialized` to distinguish a complete
flat window from warm-up. Raw values represent point bars.

## Consequences

Retaining the left boundary and N endpoints allows constant work per update.
The totals use the existing exact fallback so a small movement survives
eviction of a large one. Each total returns to decimal arithmetic once it
fits exactly, so an extreme bar need not penalize every subsequent window.
An unrepresentable result raises
`OverflowException` before advancing either line. Reset discards the seed
and totals. The public change adds a concrete type and factory name without
changing the indicator interface. The `ind.vortex` strategy node reads both
ratios from one indicator instance. Its `ready` port distinguishes warm-up
from a complete zero-range window. Neither ratio has a fixed upper bound.
