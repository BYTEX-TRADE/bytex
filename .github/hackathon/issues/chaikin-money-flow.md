# Add Chaikin Money Flow (CMF) to Bytex.Indicators

**Labels**  `good first issue` · `hackathon`

Measure volume-weighted closing pressure over a rolling bar window. Multiply each bar’s volume by `(2 × close − high − low) / (high − low)`, sum those amounts, and divide by total window volume. A zero-range bar contributes zero signed volume. Define the zero-volume window result in the docs.

- Add the indicator class under `src/Bytex.Indicators/` and expose it under `CMF` in the [built-in factory](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/IndicatorFactory.cs). Follow the existing decimal outputs, `HasInputs`, `IsInitialized` and `Reset()` conventions. [Related indicators](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/Momentum.cs).
- Add a numerical test under `tests/Bytex.Indicators.Tests/` with an independently derived expectation. With period 2, use `(high, low, close, volume)` values `(12,8,11,3), (12,8,8,1)`. Signed volumes are 1.5 and −1, total volume is 4, and CMF is 0.125. [Example tests](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/tests/Bytex.Indicators.Tests/ExtendedIndicatorTests.cs).
- Add one row to the [indicator guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/concepts/indicators.md) naming the factory key, class, parameters and outputs. Record the warm-up or special-case convention where it affects interpretation. Documentation quality counts toward paid places. A missing or incomplete guide row alone does not prevent shortlisting.

Run `dotnet test tests/Bytex.Indicators.Tests/Bytex.Indicators.Tests.csproj` to check the indicator and factory tests.

Your pull request is your claim; no separate claim is needed. One indicator per person. The indicator track offers four $50 places across the eight starter indicators. Every submission that passes review and eligibility gets `bounty-accepted` and counts toward the Volume bonus; paid places go to the strongest accepted submissions under the published criteria.
