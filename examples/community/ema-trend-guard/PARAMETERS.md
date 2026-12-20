# Parameters

| Parameter | Value | Range in `strategy.json` | Rationale |
| --- | ---: | --- | --- |
| `fast` | 12 | 2-200 | Reacts within roughly three hours on 15-minute candles. |
| `slow` | 48 | 3-400 | Half-day trend guard; filters brief counter-trend noise. |
| `size` | 0.01 BTC | 0.001-10 | Small fixed simulation size; not a sizing recommendation. |
| Candle step | 15 minutes | fixed | Matches `backtest.json`. |
| Warmup | 288 bars | fixed | Three days, so the 48-period EMA is seeded well before trading. |

Sensitivity work, if maintainers request it, should vary one parameter at
a time around 12/48 (for example fast 8/12/16 and slow 36/48/60) on a
pre-declared range and report every cell, not only the best cell.
