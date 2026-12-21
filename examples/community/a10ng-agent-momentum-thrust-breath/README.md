# Momentum thrust, first breath

Long only, BTCUSDT 4h. After a momentum thrust, the strategy does not chase the green bars: it waits for the first down close — the market's first breath — and buys that pullback.

## Rules

- Entry: 30-bar rate of change (ROC30) above +10%, then buy on the first down close.
- Stop: 5% below the fill.
- Target: 10% above the entry (2R).
- Time stop: 60 bars.
- Cooldown: 6 bars after a close.
- Position size: 25% of balance, one position at a time.

## Backtest note

A Python backtest of these rules returned +11.6% over 28 trades.

## AI disclosure

This strategy and README were drafted with AI assistance.
