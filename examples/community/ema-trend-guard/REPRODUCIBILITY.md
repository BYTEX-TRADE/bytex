# Reproducibility

- Upstream: `BYTEX-TRADE/bytex`
- Fork / author: `jin0502/bytex` (@jin0502)
- Branch: `feat/ema-trend-guard-community-strategy`
- Packet path: `examples/community/ema-trend-guard/` (exactly 13 files,
  listed in `manifest.json`)
- Engine reference: `bytex/0.11.0`
- Strategy document schema: `2.0`, id
  `community-ema-trend-guard-jin0502`
- Seed: 42; deterministic execution expected.

To reproduce a future result: check out the branch, validate
`strategy.json`, run the backtest pinned in `backtest.json` on a
pre-declared range, and compare the recorded output in `result.json`
byte-for-byte across two runs.
