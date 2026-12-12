# Add Williams %R to Bytex.Indicators

**Labels**  `good first issue` · `hackathon`

Measure where the latest close sits in the high–low range of the last `period` bars. Include the current bar and expose `−100 × (highestHigh − close) / (highestHigh − lowestLow)`. A rolling period of 14 and a flat-window reading of −50 are suggested defaults.

- Add the indicator class under `src/Bytex.Indicators/` and expose it under `WILLR` in the [built-in factory](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/IndicatorFactory.cs). Follow the existing decimal outputs, `HasInputs`, `IsInitialized` and `Reset()` conventions. [Related indicators](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/Oscillators.cs).
- Add a numerical test under `tests/Bytex.Indicators.Tests/` with an independently derived expectation. For period 3, feed `(high, low, close)` values `(10,8,9), (12,9,10), (11,8,9)`. The final range is 8–12 and the close is 9, so the first complete result is −75. A close at the highest high gives 0. [Example tests](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/tests/Bytex.Indicators.Tests/StochasticsTests.cs).
- Add one row to the [indicator guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/concepts/indicators.md) naming the factory key, class, parameters and outputs. Record the warm-up or special-case convention where it affects interpretation.

Run `dotnet test tests/Bytex.Indicators.Tests/Bytex.Indicators.Tests.csproj` to check the indicator and factory tests.

One person may claim one issue. Comment here to claim it and wait for a maintainer to assign it. The indicator track offers four $50 bounties across eight starter issues. Payment is for an accepted bounty contribution.
