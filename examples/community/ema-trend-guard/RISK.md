# Risk notes

- **Whipsaw:** EMA crosses lag price; in ranging markets repeated entries
  and exits can lose to fees and slippage. The 48-period guard reduces,
  but does not remove, this failure mode.
- **Gap risk:** exits only trigger on a cross, so a fast adverse move can
  produce a large single-trade loss. There is deliberately no stop-loss
  node in v1 so the packet stays a clean document-strategy example.
- **No leverage, no shorting:** long-only, fixed 0.01 BTC simulation size.
- **Simulation only:** `SIM/BTCUSDT`; do not point this packet at a live
  account without independent review, paper trading, and risk limits.
- **No performance claim:** `result.json` is `not_run` until a reproducible
  Bytex execution is recorded.
