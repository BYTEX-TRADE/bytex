# 0014 · Kaufman's Adaptive Moving Average (KAMA)

- **Status:** accepted
- **Context:** `Bytex.Indicators` and `Bytex.Documents`

## Problem

Moving averages with a fixed smoothing constant either lag during sustained trends or whipsaw during sideways noise. Perry Kaufman's Adaptive Moving Average (KAMA) adjusts its smoothing constant on each bar using the efficiency ratio over a rolling lookback window. Adding KAMA to the public surface of `Bytex.Indicators` and the built-in strategy document catalog requires pinning its seeding, warm-up, zero-path, and overflow-safety conventions.

## Decision

1. **Class and factory contract:** Expose `KaufmanAdaptiveMovingAverage : Indicator` in `Bytex.Indicators` with defaults `period = 10`, `fastPeriod = 2`, `slowPeriod = 30`, and `PriceType.Last`, registered under `"KAMA"` in `BuiltinIndicatorFactory` with parameters `period`, `fast`, `slow`, and `priceType`. Format `Name` with `CultureInfo.InvariantCulture` as `KAMA({period},{fastPeriod},{slowPeriod})`.
2. **Seeding and warm-up:** Seed KAMA on input `Period` with the exact arithmetic mean of the first `Period` prices. Flip `IsInitialized` to `true` on input `Period + 1`, when the first full-lookback `EfficiencyRatio` (requiring `Period` consecutive price steps) and adaptive smoothing update are produced. This matches the `Period + 1` warm-up convention of `RSI`, `ROC`, `AROON`, and `CMO`.
3. **Zero-length path and constant series:** When the sum of absolute step changes over the lookback is zero, report `EfficiencyRatio = 0m` and use the slow squared constant `(2 / (slowPeriod + 1))^2`. When `price == previousKama`, return `previousKama` directly to prevent rounding drift on non-terminating decimals.
4. **Exact decimal arithmetic:** Maintain the seed sum and rolling path-length sum with `WindowTotal` (`BigInteger` fallback on precision loss or overflow) and compute `EfficiencyRatio` in exact `BigInteger` units whenever the rolling volatility exceeds `decimal.MaxValue` or `price - oldest` overflows, keeping updates `O(1)` per bar and atomic on failure.
5. **Document catalog node:** Expose `ind.kama` in `Bytex.Documents` with outputs `value` (`PortUnit.Price`) and `efficiency` (`PortUnit.Ratio`, `[0, 1]`), plus `ready`.

## Consequences

- Strategies written in C# or strategy JSON documents can consume both the adaptive price line and its `[0, 1]` efficiency ratio without custom plugins.
- `api/Bytex.Indicators.txt` records the new public type; no existing indicator or document contract changes.
