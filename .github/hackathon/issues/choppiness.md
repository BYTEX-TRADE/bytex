# Add Choppiness Index to Bytex.Indicators

**Labels**  `good first issue` · `hackathon`

For a period of at least two bars, calculate `100 × log10(sum(trueRange) / (highestHigh − lowestLow)) / log10(period)`. Use the previous close for true range and the high–low range on the first input. Document the behavior when the entire price range is zero.

- Add the indicator class under `src/Bytex.Indicators/` and expose it under `CHOP` in the [built-in factory](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/IndicatorFactory.cs). Follow the existing decimal outputs, `HasInputs`, `IsInitialized` and `Reset()` conventions. [Related indicators](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/Volatility.cs).
- Add a numerical test under `tests/Bytex.Indicators.Tests/` with an independently derived expectation. At period 2, bars `(high, low, close) = (2,1,2), (3,2,3)` give 0. Two repetitions of `(2,0,1)` give 100. In the first case the ratio inside the logarithm is 1, and in the second it is 2. [Example tests](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/tests/Bytex.Indicators.Tests/AverageTrueRangeTests.cs).
- Add one row to the [indicator guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/concepts/indicators.md) naming the factory key, class, parameters and outputs. Record the warm-up or special-case convention where it affects interpretation. Documentation quality counts toward paid places. A missing or incomplete guide row alone does not prevent shortlisting.

Run `dotnet test tests/Bytex.Indicators.Tests/Bytex.Indicators.Tests.csproj` to check the indicator and factory tests.

Your pull request is your claim; no separate claim is needed. One indicator per person. The indicator track offers four $50 places across the eight starter indicators. Every submission that passes review and eligibility gets `bounty-accepted` and counts toward the Volume bonus; paid places go to the strongest accepted submissions under the published criteria.
