# RSI dip in trend (danitejho)

A mean-reversion entry gated by a trend filter, as a version 2 strategy
document (`strategy.json`). The idea: short RSI washouts are only worth
buying when the broader trend is still up, so the strategy stays flat in
downtrends instead of catching falling knives.

- **Market / timeframe:** SIM BTCUSDT, 1-minute bars (`bx-market:v2/SIM/BTCUSDT`).
- **Entry:** RSI(14) below 32 **and** close above SMA(120), market buy
  0.25 BTC, only when flat.
- **Exit:** RSI(14) recovers above 55, market close of the whole position.
- **Sizing / risk:** fixed 0.25 BTC per trade, one position at a time
  (`onlyWhenFlat`), no leverage, cash account. Parameters (`rsiPeriod`,
  `trendPeriod`, `dipLevel`, `exitLevel`, `size`) are exposed for sweeps.

## Reproduce

Engine commit `9a6856b11a0cf7aad80eb03e0866953200437563` (Engine 1.0.1),
.NET 10 SDK. Data is the repository's generated sample catalog (seeded
synthetic bars, no subscription or venue account needed):

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/danitejho-rsi-dip-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/danitejho-rsi-dip-trend/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account at 1,000,000 USDT + 10 BTC over
the 5,000 generated 1-minute bars (2025-01-01T00:01Z to
2025-01-04T11:20Z) with the engine's default simulated fees/fills and no
parameter overrides.

## Reported result (`result.json`)

Figures a reviewer can check in `reports/danitejho-rsi-dip-trend/result.json`
(all money in USDT unless noted):

- Orders 6, positions 3 (all closed, none open), win rate 0%.
- USDT end balance 999,867.95, PnL -132.05 (-0.01%), fees 80.89.
- Max drawdown 136.45 USDT (0.01%).

Honest note: on this short synthetic sample the dip entries did not pay —
fees are most of the loss, and three trades is far too few to judge the
idea. The submission is the runnable document plus a reproducible run, not
a performance claim.
