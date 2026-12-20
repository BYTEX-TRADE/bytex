# EMA Trend Guard

Community strategy packet by @jin0502 for Bytex.

## Idea

A long-only trend-following document strategy for simulated `BTCUSDT` on
15-minute candles. It enters when the 12-period EMA crosses above the
48-period EMA and exits (goes flat) when the 12-period EMA crosses below
the 48-period EMA. The slower 48-period leg is the "guard": it keeps the
strategy out of short-lived noise that a 10/30 cross would trade.

## Status

Research packet, not a performance claim. `result.json` intentionally
records `not_run` instead of invented metrics; see `VALIDATION.md` for the
exact steps required to produce a reproducible result before any merge
decision.

## Packet contents (13 files)

1. `README.md` — this overview
2. `strategy.json` — Bytex strategy document (schema 2.0)
3. `backtest.json` — pinned backtest configuration
4. `result.json` — result record (currently `not_run`)
5. `manifest.json` — packet manifest
6. `PARAMETERS.md` — parameter rationale and ranges
7. `RISK.md` — risk notes
8. `VALIDATION.md` — validation protocol
9. `REPRODUCIBILITY.md` — reproduction steps
10. `ASSUMPTIONS.md` — explicit assumptions
11. `DATA.md` — data requirements
12. `CHECKLIST.md` — reviewer checklist
13. `CHANGELOG.md` — packet history

## Safety

Simulation only (`SIM/BTCUSDT`). No live-trading credentials, no order
placement outside the Bytex simulator, and no return promises.
