# Indicator track: Stochastic RSI — XIAOD

One of the eight named indicators (Williams %R, **Stoch RSI**, TRIX, KAMA,
TEMA, Chaikin Money Flow, Vortex, Choppiness). Author: XIAOD.
AI assistance was used; expected test values were computed independently
of the C# code (see below). Built and tested 2026-12-25 against engine
commit `0cc833d` (.NET 10.0.405): full solution build 0 warnings/errors
with the indicator, factory line, docs line and API block applied.
`dotnet test` could not connect to its testhost in the run VM (runner
environment limit, also hits the stock suite), so the 8 test methods
were executed via a console harness referencing the built
Bytex.Indicators assembly: **8 passed, 0 failed**. Re-run
`dotnet test tests/Bytex.Indicators.Tests --filter StochasticRsi` in a
normal environment before merging.

## Files for the pull request (one change, per CONTRIBUTING.md)

| File in this folder | Goes to |
|---|---|
| `StochasticRsi.cs` | `src/Bytex.Indicators/StochasticRsi.cs` (new file) |
| `StochasticRsiTests.cs` | `tests/Bytex.Indicators.Tests/StochasticRsiTests.cs` (new file) |
| docs line below | `docs/concepts/indicators.md`, indicator table |
| factory line below | `src/Bytex.Indicators/IndicatorFactory.cs`, `Builders` |
| api block below | `api/Bytex.Indicators.txt` (alphabetical position) |

Docs line:

```markdown
| Stochastic RSI | `StochasticRsi(rsiPeriod, stochPeriod, dPeriod)` | `ValueK`, `ValueD`, `Rsi` 0–100 |
```

Factory line:

```csharp
["STOCHRSI"] = p => new StochasticRsi(Int(p, "rsi", StochasticRsi.DefaultRsiPeriod), Int(p, "stoch", StochasticRsi.DefaultStochPeriod), Int(p, "d", StochasticRsi.DefaultDPeriod), PriceTypeOf(p)),
```

API surface block (verify against the surface test's own output; if it
disagrees, paste what the test prints):

```text
class Bytex.Indicators.StochasticRsi : Bytex.Indicators.Indicator, Bytex.Core.Indicators.IIndicator
    .ctor(System.Int32 rsiPeriod = 14, System.Int32 stochPeriod = 14, System.Int32 dPeriod = 3, Bytex.Core.Model.PriceType priceType = Last)
    DefaultDPeriod = 3 : System.Int32
    DefaultRsiPeriod = 14 : System.Int32
    DefaultStochPeriod = 14 : System.Int32
    DPeriod : System.Int32 { get; }
    Reset() -> System.Void
    Rsi : System.Decimal { get; }
    RsiPeriod : System.Int32 { get; }
    StochPeriod : System.Int32 { get; }
    UpdateRaw(System.Decimal value) -> System.Void
    ValueD : System.Decimal { get; }
    ValueK : System.Decimal { get; }
```

## Design decisions (the parts a reviewer will check)

- **Warm-up is textbook, not eager.** %K waits for `stochPeriod`
  *initialised* RSI values; RSI readings from before the RSI itself is
  initialised never enter the window. `IsInitialized` first turns true
  after `rsiPeriod + stochPeriod + dPeriod − 1` prices (30 with defaults),
  matching how `Stochastics` treats %D.
- **Flat RSI window → 50.** When RSI is pinned (e.g. 100 in a one-way
  market) HH == LL; reporting the midpoint matches `Stochastics`'
  zero-range convention instead of dividing by zero or pinning %K at an
  extreme the data does not support.
- **Composition, not reimplementation.** Built from the engine's own
  `RelativeStrengthIndex`, `RollingWindow` and `SimpleMovingAverage`, so
  Wilder seeding and decimal behaviour stay identical to the rest of the
  library. `Rsi` is exposed so strategies don't run a duplicate RSI.
- **Decimal only**, period validation via
  `ArgumentOutOfRangeException.ThrowIfLessThan`, `Reset()` clears all
  three components — same contract as the neighbouring indicators.

## Independent verification

`reference_check.py` recomputes every expected value in the test file from
the textbook definitions in Python (`Decimal`, 28-digit precision), plus a
hand-verifiable small case (rsi=2: RSI sequence 100 → 50 → 25 → 62.5 is
checkable on paper). Run it: `python3 reference_check.py`.

## Verification done (2026-12-25)

```sh
dotnet build   # succeeded, 0 warnings, 0 errors (with all five files applied)
# dotnet test: testhost connection failure in the run VM (environment)
# console harness over the same test methods: 8 passed, 0 failed
```
