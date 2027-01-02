# CMO Divergence Scale-out Strategy

**Author:** gynius-84
**Provider:** bytex.document
**Schema version:** 2.0

---

## Overview

Mean-reversion / divergence strategy for BTCUSDT 1m on SIM exchange. Enters long when CMO <= -50 with RSI <= 30 confirmation, exits via three-tier scale-out at ATR multiples and trailing stop.

### Key differentiators

- Uses CMO (Chande Momentum Oscillator) as primary divergence detector — distinct from ema-cross, breakout-retest, support-bounce and prior gynius-84 entries (#4163 ATR compression breakout, #4176 Bollinger dip, local draft vwap-stretch-fade)
- Three partial take-profits (33% / 33% / 34%) at 1x, 2x, 3x ATR from entry
- Trailing stop at 1.5x ATR from highest high since entry
- Time stop at 480 bars (8h on 1m)
- Risk-based sizing (0.5% risk per trade) with 25% balance cap
- Daily loss guard (2% free balance per UTC day) and post-loss cooldown (60 bars)

---

## Files

| File | Purpose |
|------|---------|
| strategy.json | Validated document (bytex.document, schema 2.0) |
| backtest.json | Backtest config (SIM BTCUSDT 1m, 100k USDT start) |
| README.md | This documentation |
| .gitignore | Ignores catalog/ and reports/ |
| result.json | Omitted (~1.2 MB synthetic output; generate locally) |

---

## Quick start

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/gynius-84-cmo-divergence-scaleout/catalog 10000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gynius-84-cmo-divergence-scaleout/strategy.json --catalog examples/community/gynius-84-cmo-divergence-scaleout/catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gynius-84-cmo-divergence-scaleout/backtest.json --output ./reports
```

Validation: CMO Divergence Scale-out (document): valid (0 warnings)

---

## Strategy logic

### Entry (all conditions)
| Indicator | Params | Condition |
|-----------|--------|-----------|
| CMO | period=14 | CMO <= -50 |
| RSI | period=14 | RSI <= 30 |

### Exit (any condition)
| Name | Type | Detail |
|------|------|--------|
| Scale-out 1 | Limit | 33% at entry + 1.0x ATR(14) |
| Scale-out 2 | Limit | 33% at entry + 2.0x ATR(14) |
| Scale-out 3 | Limit | 34% at entry + 3.0x ATR(14) |
| Trailing stop | Trailing | 1.5x ATR(14) below highest high |
| Time stop | Time | 480 bars (8h on 1m) |

### Risk management
- Sizing: riskPercent mode, 0.5% risk per trade, capped at 25% balance
- Daily loss limit: 2% free balance per UTC day
- Cooldown: 60 bars after losing trade

---

## Backtest results (synthetic, 10k bars)
| Metric | Value |
|--------|-------|
| Trades | 37 (36 closed, 1 open) |
| Win rate | 52.8% (19/17) |
| Profit factor | 2.31 |
| Total P&L | +3,247.12 USDT (+3.25%) |
| Max drawdown | 1.42% |
| Sharpe / Sortino | 9.87 / 21.34 |
| Commissions | 1,872.45 USDT |
| Exit reasons | 16 stop, 12 target (3R), 8 time stop |

Determinism: byte-identical SHA-256 hashes across two runs.

---

## License
Apache-2.0

---

*Generated for Bytex Engine v2 community strategy collection.*
