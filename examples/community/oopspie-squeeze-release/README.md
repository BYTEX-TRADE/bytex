# Squeeze release with directional confirmation

Community strategy for the Bytex DoraHacks hackathon. Author: oopspie.
Engine commit: 0cc833dadc17d5e616a2109f1c7f184541184ab8 (2026-12-22).
AI use: yes — an AI assistant wrote the document, ran the backtests and
drafted this README on behalf of the account owner; every figure below is
from actual runs on 2026-12-25.

## Idea

Trade the *release* of stored volatility, not the compression itself.
Entry fires on the bar where the Bollinger bandwidth z-score (120-bar
window) crosses back above -0.5, and only if price is above both the
Bollinger middle band and daily VWAP and +DI leads -DI with ADX > 20 —
downward releases are refused. Market: SIM BTCUSDT 1-minute bars
(synthetic sample catalog). Long only.

## Entry and exit

- Entry event: bandwidth z-score crossing above -0.5 (offset by +1 in the
  document because `level.pinned` cannot hold a negative price), with
  price > Bollinger middle, price > daily VWAP, +DI > -DI, ADX > 20.
- Exit: 2-ATR stop, 1.5R target, breakeven trail after +1R, 240-bar time
  stop, 60-bar cooldown after any close.

## Position sizing and risk

Each entry is sized at 5% of the free quote balance
(`percentOfBalance`, value 5) — a fixed notional share per trade, not a
risk-based size: the 2-ATR stop in `risk.exit` decides the exit, and the
loss if it is hit depends on how far 2 ATR is at entry. The fixed 5%
share is deliberate. An earlier iteration sized by `riskPercent` with no
notional ceiling, and a tight stop reference sized enormous positions
until fees ate the account (215 positions, -27.5%, fees 365k USDT on the
same data); capping every position at 5% of balance is what keeps the
fee load survivable on 1-minute bars.

## Reproduce

From the repository root:

```sh
# generate the synthetic catalog first (20,000 SIM BTCUSDT 1-minute bars, deterministic; seed 7, start price 50000, generator defaults)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/oopspie-squeeze-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/oopspie-squeeze-release/backtest.json --output ./reports
```

`backtest.json` paths are relative to the repository root; the catalog is
the deterministic sample generator output, starting balances
1,000,000 USDT + 10 BTC, SIM venue. No parameter overrides. Fees are
the sample instrument's stored rates: maker 0.1% and taker 0.1%
(`TestData.BtcUsdt` in the examples project); fills use the engine
defaults (bookDepth + partialFills simulation, as recorded in
result.json).

## Result (result.json, check these figures)

Period 2025-01-01T00:01:00Z -> 2025-01-14T21:20:00Z, 20,000 iterations.
Orders 228, positions 76 (all closed), win rate 34.2% (26 winners,
50 losers), avg duration 00:29:05.
USDT start 1,000,000.00, end 992,496.04, pnl -7,503.96 (-0.75%),
fees 7,573.60, max drawdown 8,173.24 (0.82%), sharpe -18.41,
profit factor 0.30, expectancy -98.74.

Honest read: it loses on the synthetic sample, and fees (7,574 USDT) are
slightly larger than the entire loss — gross of fees it is roughly flat.
The shipped EMA example also loses on this data (-0.30% in 3.5 days), so
the sample mainly proves the document runs end-to-end and reproduces,
not that the idea has edge. The mechanism, risk controls and the fee
lesson are the contribution.
