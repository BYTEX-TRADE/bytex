# Close-location hold

A long-only strategy that buys persistent closes near the high of the bar, and skips the bar when that range is a blow-off relative to recent volatility.

## Idea

Close location is `(close - low) / (high - low)`. A bar that closes in the top quarter of its own range finished the period with buyers in control. This strategy waits until that has been true for three bars in a row, and only then if the bar's high-low range is still under 1.5 times the 14-bar average true range. A zero-width bar (range at or under 0.01) is ignored, because the ratio is undefined.

It does not cross two moving averages, and it does not fade a band. The entry is the persistence of where the close sits inside the bar.

## Market and timeframe

`bx-market:v2/SIM/BTCUSDT`, one-minute last-price bars from the sample catalog. The catalog is generated, not downloaded. Seed 7, start price 50000, 5000 bars. Fees are the sample instrument's 0.001 maker and 0.001 taker. Starting balances are 1000000 USDT and 10 BTC.

## Risk rules

- One position. A new buy is skipped while a position is open.
- Size 0.05 BTC, and never more than 10000 USDT notional or 5 percent of the free quote balance.
- Stop 1 percent under the fill.
- Target 1.5 times the entry-to-stop distance.
- Time stop after 20 bars.
- No trail.
- After a losing close, no new entry for 6 bars.
- No new entry once the UTC day's realised loss on the instrument reaches 5000 USDT.

## Reproduce

From the repository root, Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` plus this directory. .NET SDK 10.0.405 (global.json asks for 10.0.100 with roll-forward).

```sh
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/milanicode-close-location-hold/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/milanicode-close-location-hold/backtest.json --output ./reports
```

`result.json` in this directory is the engine result from that command. Figures a reviewer can check are recorded here after the run. Currency is USDT for cash PnL. Quantity is BTC.

## Result

Run id `milanicode-close-location-hold`. Period 2025-01-01 00:01:00Z through 2025-01-04 11:20:00Z. 5000 bars in 0.444 seconds.

| Figure | Value |
| --- | --- |
| Orders | 68 |
| Positions | 17 closed, 0 open |
| Win rate | 23.5 percent (4 winners, 13 losers) |
| Average position duration | 20 minutes |
| USDT start | 1,000,000.00 |
| USDT end | 999,927.49 |
| USDT PnL | -72.51 (-0.01 percent), all realized |
| Fees | 90.54 USDT |
| Max drawdown | 75.47 USDT (0.01 percent) |
| Sharpe | -21.30 |
| Sortino | -13.34 |
| Profit factor | 0.31 |
| Expectancy | -4.27 USDT per position |
| BTC | unchanged at 10.00 |

The average hold of 20 minutes matches the 20-bar time stop on one-minute bars. The sample walk lost money. That is the recorded result, not a tuned one.
