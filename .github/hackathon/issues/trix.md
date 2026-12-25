# Add TRIX to Bytex.Indicators

**Labels**  `good first issue` · `hackathon`

Report the one-period percentage change in the third of three successive EMAs of equal period. Use the Engine EMA seed, then compare consecutive third-stage values. Document the first valid observation and the convention for a zero previous value.

- Add the indicator class under `src/Bytex.Indicators/` and expose it under `TRIX` in the [built-in factory](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/IndicatorFactory.cs). Follow the existing decimal outputs, `HasInputs`, `IsInitialized` and `Reset()` conventions. [Related indicators](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/Oscillators.cs).
- Add a numerical test under `tests/Bytex.Indicators.Tests/` with an independently derived expectation. For period 3, feed seven closes of 8 followed by 16. The three EMAs end at 12, 10 and 9. The previous third EMA was 8, giving a TRIX value of `100 × (9/8 − 1) = 12.5`. [Example tests](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/tests/Bytex.Indicators.Tests/RateOfChangeTests.cs).
- Add one row to the [indicator guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/concepts/indicators.md) naming the factory key, class, parameters and outputs. Record the warm-up or special-case convention where it affects interpretation. Documentation quality counts toward paid places. A missing or incomplete guide row alone does not prevent shortlisting.

Run `dotnet test tests/Bytex.Indicators.Tests/Bytex.Indicators.Tests.csproj` to check the indicator and factory tests.

Your pull request is your claim; no separate claim is needed. One indicator per person. The indicator track offers four $50 places across the eight starter indicators. Every submission that passes review and eligibility gets `bounty-accepted` and counts toward the Volume bonus; paid places go to the strongest accepted submissions under the published criteria.
