# ADX-filtered Donchian breakout

Channel breakouts fail mostly in chop: price pokes above the range, the
strategy pays taker fees, and the move dies. This document adds a directional
strength gate so breakouts only trade when a trend is actually present.

## Idea

- **Market / input**: BTCUSDT, 1-minute bars (SIM venue in the backtest).
- **Entry** (all must hold on a bar close):
  - close crosses above the 30-bar Donchian upper channel (current bar excluded);
  - ADX(14) > 22 — a trend exists, not just noise;
  - +DI > −DI — the trend points up;
  - RSI(14) < 75 — not already stretched.
- **Sizing**: risk 0.5% of equity per trade, sized off the ATR stop distance.
- **Exit**: stop at the channel lower band minus 2×ATR(14); target 2.5R;
  trail to breakeven after +1R; time stop after 240 bars so a dead trade
  does not sit open.
- One position at a time (`onlyWhenFlat`), repeats after each close.

Parameters (`channel`, `adxMin`, `rsiCap`, `atrMult`, `riskPct`) are declared
in `strategy.json` with ranges; the submitted run uses the defaults.

## Reproduce

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d` (Release 1.0.1),
.NET SDK 10.0.100. Data is the repository's seeded synthetic catalog
(5,000 one-minute bars), generated locally — no subscription data:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/owenshao123-adx-donchian-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/owenshao123-adx-donchian-breakout/backtest.json \
  --output ./reports
```

`result.json` is the Engine output of that run. Figures a reviewer can check
(fills, final USDT balance, max drawdown) are quoted in the PR description
from the same run. Currency: USDT; balances start at 1,000,000 USDT + 10 BTC.

Note: synthetic random-walk data proves the document runs and the risk rules
fire; it is not evidence of edge on real markets. AI-assisted authorship,
run and verified locally before submission.
