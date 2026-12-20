# Assumptions

1. Signals are evaluated on closed 15-minute candles only.
2. Fills occur at the next bar open with 1-bar latency, 5 bps fees and
   2 bps slippage, as pinned in `backtest.json`.
3. The market is the Bytex simulator (`SIM/BTCUSDT`); liquidity is assumed
   sufficient for a fixed 0.01 BTC order.
4. No funding, borrow, tax or exchange-outage effects are modeled.
5. EMA seeding uses the engine default after the 288-bar warmup.
6. A position is opened only when flat (`onlyWhenFlat`), and the only
   exit is the downward EMA cross.

Any change to these assumptions is a new packet version and must be
recorded in `CHANGELOG.md`.
