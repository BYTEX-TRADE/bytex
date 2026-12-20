# Reviewer checklist

- [ ] Packet contains exactly the 13 files in `manifest.json`.
- [ ] `strategy.json` validates against the Bytex document schema (2.0).
- [ ] Parameters in `strategy.json`, `backtest.json` and `PARAMETERS.md`
      agree (fast 12, slow 48, size 0.01, 15-minute candles).
- [ ] `result.json` is either honestly `not_run` or backed by a recorded,
      reproducible execution.
- [ ] Risk and assumption notes are present and simulation-only.
- [ ] No credentials, live endpoints or return promises anywhere.
