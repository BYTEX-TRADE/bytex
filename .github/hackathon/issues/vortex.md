# Add Vortex Indicator to Bytex.Indicators

**Labels**  `good first issue` · `hackathon`

Expose the positive and negative Vortex ratios. Each uses the sum of directional movements divided by summed true range over the same period. Positive movement is `abs(high − previousLow)` and negative movement is `abs(low − previousHigh)`. True range includes the previous close.

- Add the indicator class under `src/Bytex.Indicators/` and expose it under `VORTEX` in the [built-in factory](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/IndicatorFactory.cs). Follow the existing decimal outputs, `HasInputs`, `IsInitialized` and `Reset()` conventions. [Related indicators](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/Volatility.cs).
- Add a numerical test under `tests/Bytex.Indicators.Tests/` with an independently derived expectation. For two transitions, use `(high, low, close)` values `(10,8,9), (12,9,11), (13,10,12)`. True ranges sum to 6. The positive line is `8/6` and the negative line is `3/6`. [Example tests](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/tests/Bytex.Indicators.Tests/AverageDirectionalIndexTests.cs).
- Add one row to the [indicator guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/concepts/indicators.md) naming the factory key, class, parameters and outputs. Record the warm-up or special-case convention where it affects interpretation.

Run `dotnet test tests/Bytex.Indicators.Tests/Bytex.Indicators.Tests.csproj` to check the indicator and factory tests.

One person may claim one issue. Comment here to claim it and wait for a maintainer to assign it. The indicator track offers four $50 bounties across eight starter issues. Payment is for an accepted bounty contribution.
