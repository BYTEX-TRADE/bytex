# Test on older prices: the plan

Written and committed before the strategy was run on any of this data.

- **Rules:** `CascadeGuard/strategy.json` as it is in the commit that adds this file. Nothing in it changes after the result is known.
- **Data:** Bybit BTCUSDT perpetual, 5-minute bars and funding, from the first bar Bybit returns (25 March 2020) to 25 August 2025, where the data used so far begins. 569,826 bars, 5,936 funding rates, no gaps, SHA-256 `f8a816e87b2e22f5c4a870e7f1d4959e1632982b5e2a4b52fc06d43af2635067`.
- **Engine:** 1.0.3, commit `3019939`.
- **Run once:** the engine backtest in `older/backtest.json`, and `StressReplay run` on the same data for the guard on against off, with its five crash windows chosen by the same rule as before.
- **Published whatever it says:** end balance, fees, fills, closed positions, maximum drawdown, the result of each calendar year, and the guard's effect.

The entry and exit settings were never tuned on these years, but they are common textbook values and the EMA filter was added after a loss on the later data. This is one market, so it is a check, not proof.
