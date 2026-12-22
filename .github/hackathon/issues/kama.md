# Add Kaufman’s Adaptive Moving Average (KAMA) to Bytex.Indicators

**Labels**  `good first issue` · `hackathon`

Calculate efficiency as absolute net price change divided by the sum of absolute changes over the lookback. Square the interpolation between the slow and fast EMA constants before applying it to the gap between price and the previous KAMA. Seed with the mean of the first window. A zero-length price path has efficiency 0.

- Add the indicator class under `src/Bytex.Indicators/` and expose it under `KAMA` in the [built-in factory](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/IndicatorFactory.cs). Follow the existing decimal outputs, `HasInputs`, `IsInitialized` and `Reset()` conventions. [Related indicators](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/src/Bytex.Indicators/MovingAverages.cs).
- Add a numerical test under `tests/Bytex.Indicators.Tests/` with an independently derived expectation. Use lookback 2, fast period 2, slow period 3. Prices `10, 10, 14` have efficiency 1 and produce `10 + 16/9`. A fresh instance receiving `10, 12, 10` has efficiency 0 and produces 10.75. [Example tests](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/tests/Bytex.Indicators.Tests/ExponentialMovingAverageTests.cs).
- Add one row to the [indicator guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/concepts/indicators.md) naming the factory key, class, parameters and outputs. Record the warm-up or special-case convention where it affects interpretation. Documentation quality counts toward paid places. A missing or incomplete guide row alone does not prevent shortlisting.

Run `dotnet test tests/Bytex.Indicators.Tests/Bytex.Indicators.Tests.csproj` to check the indicator and factory tests.

Your pull request is your claim; no separate claim is needed. One indicator per person. The indicator track offers four $50 places across the eight starter indicators. Every submission that passes review and eligibility gets `bounty-accepted` and counts toward the Volume bonus; paid places go to the strongest accepted submissions under the published criteria.
