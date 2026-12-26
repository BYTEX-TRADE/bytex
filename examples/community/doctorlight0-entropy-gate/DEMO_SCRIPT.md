# Entropy Gate concise demo script

Target duration: 3–5 minutes.

1. **Problem (20 seconds):** State that direction alone is not enough; Entropy Gate asks whether
   recent returns have enough structure to justify a momentum trade.
2. **Architecture (45 seconds):** Show the strategy and plugin provider, then explain Bytex bar
   subscription, indicators, portfolio, and order factory integration.
3. **Variants (45 seconds):** Contrast momentum baseline, entropy filter, and persistence/deterioration.
4. **Risk (45 seconds):** Explain ATR stop, 0.5% target risk, fee-inclusive affordability,
   one-position and duplicate-order guards, and UTC daily-loss gate.
5. **Validation (45 seconds):** Run or show the 26-check deterministic test console and explain
   that structured up-trend checks enter while random movement is rejected.
6. **Synthetic backtest (45 seconds):** Show the three-run Bytex result. Explicitly label every
   value synthetic. Explain the random-walk entropy-filter variants correctly produced zero trades.
7. **Data limitation (30 seconds):** Explain Binance official archive mechanics were validated for
   one temporary day, but redistribution rights are not cleared and no real-market result is claimed.
8. **Close (15 seconds):** State that honest negative/blocked real-data status is preferable to
   fabricated performance.
