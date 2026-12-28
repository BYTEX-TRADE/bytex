# Fuenzer Chop Meter

Work in progress. This file was committed before any market data from 2024 onward was downloaded. The full README follows after the final test.

## Decision rule, fixed before the final test

The meter is supported only if, in the final Engine run, it beats the no-gate version on both total return and mean net return per trade, and at most 5% of 1,000 random gates (seed 1, engine fills) match or beat it on return. Otherwise the result is reported as not supported.

How each part is measured:

- **Final Engine run:** `backtest.json` in this directory, 2023-12-26 to 2026-12-01 UTC. The first days only warm up the meter.
- **No-gate version:** the same run with the parameter override `minFails` = -1.
- **Total return:** `returnPercent` for USDT in `result.json`.
- **Mean net return per trade:** the average of `RealizedReturn` in `positions.csv`, which is after fees.
- **Random gates:** `verify_meter.py --study --fills engine --runs 1000 --seed 1`, the line "at least as good as the meter on return".
