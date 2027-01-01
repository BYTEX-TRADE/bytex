# Squeeze release with trend-quality gate

Long-only spot strategy document (Engine v2 JSON). Market: BTCUSDT, 15-minute bars.

## Idea
Volatility compression often precedes expansion, but most breakouts out of a
squeeze fail. This document only trades the release when three independent
checks agree on the same bar close:

1. **Compression happened.** Both Bollinger Bands (20, 2.2σ) stayed inside the
   Keltner Channel (20, 1.2×ATR14) for at least 12 consecutive bars. A latch
   remembers the squeeze, because on the release bar itself the bands have
   already expanded and the squeeze condition is false again.
2. **Release.** The close crosses above the upper Bollinger band (bar-close
   confirmation, so an intra-bar spike that reverses never fires).
3. **Trend quality.** ADX(14) > 28 with +DI above −DI, and RSI(14) between 50
   and 72 — strong, but not already stretched.

## Risk rules
- Position size: risk 0.5% of balance to the stop, capped at 25% of balance notional.
- Stop: Bollinger midline minus 0.75×ATR(14). Target: 2R.
- Trail to breakeven after +1R. Time stop: 96 bars (24h on 15m).
- Cooldown: no new entry for 16 bars after a losing close. One position at a time.

## Reproduce
From the repository root (Engine commit recorded in the PR description):

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/matchaa-squeeze-release/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/matchaa-squeeze-release/backtest.json --output ./reports
```

`backtest.json` reads 15-minute SIM/BTCUSDT bars from `./catalog` and starts
with 100,000 USDT. The submitted `result.json` is the Engine output of that
exact config; check fills, final account value and maximum drawdown against it.

## Result (actually run 28 Dec 2026)

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.116,
Ubuntu 24.04. Data: Binance public spot BTCUSDT 15m klines via
`data-api.binance.vision/api/v3/klines`, 2026-07-01 11:30 UTC to
2026-12-28 11:15 UTC, 17,280 bars, imported as SIM/BTCUSDT 15m into a local
catalog (CSV sha256 `ea42e4640138b974ee8bd834fda86ea90db8f81534eab82ef188877fa4396342`).
Starting balance 100,000 USDT, engine default taker fees.

- Final account value: **100,642.37 USDT (+0.64%)**, fees 553.23 USDT
- Positions: 11 closed, 0 open; win rate 45.5% (5W/6L)
- Max drawdown: 429.02 USDT (0.42%); Sharpe 0.95; profit factor 1.93
- BTC fell roughly 17% over the same window; this is long-only and trades rarely.
- `result.json` next to this README is the unmodified Engine output; rerunning
  the config above on the same catalog reproduces it.
