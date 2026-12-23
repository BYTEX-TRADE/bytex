# Add Stochastic RSI (Stoch RSI) to Bytex.Indicators

**Labels**  `good first issue` · `hackathon`

Apply the stochastic calculation to initialized Wilder RSI readings. Expose the unsmoothed value on a 0–100 scale, using separate RSI and rolling-range lookbacks. For this convention a flat RSI range reads 50. Use the existing RSI class as an implementation reference.

- Add the indicator class under `src/Bytex.Indicators/` and expose it under `STOCHRSI` in the [built-in factory](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/IndicatorFactory.cs). Follow the existing decimal outputs, `HasInputs`, `IsInitialized` and `Reset()` conventions. [Related indicators](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/Oscillators.cs).
- Add a numerical test under `tests/Bytex.Indicators.Tests/` with an independently derived expectation. With RSI period 2, range lookback 3, and closes `10, 12, 10, 14, 12, 13`, the fifth close gives 0 and the sixth gives `300/7` (about 42.857143). Compute the expected Wilder gains and losses independently. [Example tests](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/tests/Bytex.Indicators.Tests/RelativeStrengthIndexTests.cs).
- Add one row to the [indicator guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/concepts/indicators.md) naming the factory key, class, parameters and outputs. Record the warm-up or special-case convention where it affects interpretation. Documentation quality counts toward paid places. A missing or incomplete guide row alone does not prevent shortlisting.

Run `dotnet test tests/Bytex.Indicators.Tests/Bytex.Indicators.Tests.csproj` to check the indicator and factory tests.

Your pull request is your claim; no separate claim is needed. One indicator per person. The indicator track offers four $50 places across the eight starter indicators. Every submission that passes review and eligibility gets `bounty-accepted` and counts toward the Volume bonus; paid places go to the strongest accepted submissions under the published criteria.
