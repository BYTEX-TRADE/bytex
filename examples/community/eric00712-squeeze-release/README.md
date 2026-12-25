# Squeeze release with trend filter

A long-only volatility-squeeze breakout as a version 2 strategy document
(`strategy.json`), submitted for the DoraHacks Bytex hackathon community
strategy track.

## Idea

Volatility compression tends to resolve into a directional move. This
strategy only buys that move when the broader trend already agrees, and it
refuses to chase an overbought tape:

- **Squeeze**: Bollinger bands (20 bars, 2 sigma) sit entirely inside the
  Keltner channel (20 bars, 1.5 ATR) — upper band below the Keltner upper,
  lower band above the Keltner lower.
- **Trigger**: while the squeeze is on, a bar closes crossing above the
  upper Bollinger band.
- **Filters**: close above the 100-bar EMA, ADX(14) above 25 (a real trend,
  not noise), RSI(14) below 70 (not already overbought).
- **Sizing**: fixed 5% of the free USDT balance per entry, one position at
  a time (`onlyWhenFlat`), plus a 120-bar cooldown after any close so the
  same squeeze is not re-entered repeatedly.
- **Exit**: stop below the Bollinger middle band (middle − 0.5 ATR),
  target 2R, trail to breakeven after +1R, time stop after 240 bars.

Market: SIM BTCUSDT, 1-minute bars. All thresholds are document parameters
(`bbPeriod`, `bbK`, `kcK`, `trendPeriod`, `positionPct`).

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64. Data is the repository's synthetic sample catalog
(seeded series generated locally by the examples project — no external data,
nothing to redistribute):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/eric00712-squeeze-release/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/eric00712-squeeze-release/backtest.json \
  --output ./reports
```

`backtest.json` uses starting balances of 1,000,000 USDT and 10 BTC, the
simulated venue's default fee/fill assumptions, and no parameter overrides.
The run writes `reports/eric00712-squeeze-release/result.json`; the copy
submitted here is `result.json` in this directory.

## Result (synthetic data — read it as a plumbing check, not an edge)

5,000 one-minute bars, 2025-01-01T00:01Z → 2025-01-04T11:20Z:

| Figure | Value |
| --- | --- |
| Orders / positions (closed) | 33 / 11 (11) |
| Win rate | 27.3% (3 winners, 8 losers) |
| USDT start → end | 1,000,000.00 → 998,953.43 |
| PnL | −1,046.57 USDT (−0.10%) |
| Fees | 1,099.64 USDT |
| Max drawdown | 1,046.57 USDT (0.10%) |
| Profit factor | 0.28 |

Honest read: on a seeded random walk the gross result is roughly flat and
fees are the whole loss — the filters keep trade count and drawdown small,
but this dataset cannot show whether the squeeze edge exists. The point of
the submission is a complete, validated, reproducible document strategy;
the parameters are exposed for sweeps on real archived data.

AI disclosure: this strategy and README were produced by an AI assistant
(Muse) on behalf of the account owner for the hackathon; the validation
and backtest above were actually run on 2026-12-25 and every figure comes
from that run's `result.json`.
