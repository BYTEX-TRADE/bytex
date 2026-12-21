# Session breakout

Opening range breakout on one-minute BTCUSDT bars. Each four-hour session has an opening range: the first 45 minutes of it. Once that range exists, a close above its high is the entry, and the position is closed when the session ends or the stop is hit.

The idea is not mine. Opening range breakouts are old and widely traded. What this entry adds is a small, readable implementation on top of the engine's indicators, with the exact numbers from a run anyone can repeat.

## Entry

Long only, one position per session, market orders.

- Sessions are 240 minutes, counted from 00:00 UTC, so 00:00, 04:00, 08:00, 12:00, 16:00 and 20:00.
- The first 45 bars of a session set the range high (the highest high of those bars).
- After the range is set, the first close above that high buys 0.5 BTC. One entry per session, so a stopped-out session does not re-enter.

## Exit

- The session ends. Any open position is closed on the first bar of the next session.
- Or the close falls to the entry price minus 3 ATR(14) at the time of entry. The stop is set once when the entry fills and never trails.

There is no short side and no target. The session boundary is the exit.

## Sizing

Fixed 0.5 BTC on a 1,000,000 USDT account with 10 BTC of inventory on the simulated venue. Size is not a risk decision in this configuration. A real account should size from the ATR stop distance.

## Files

| File | What it is |
| --- | --- |
| `SessionBreakout.cs` | The strategy. `SessionBreakoutConfig` holds the parameters. |
| `BytexAgent.SessionBreakout.csproj` | The plugin project. It references `src/Bytex.Core` and `src/Bytex.Indicators`. |
| `backtest.json` | The runnable configuration with the parameters used for the numbers below. |
| `result.json` | The engine output from that configuration. |

## Build and run

From the repository root, with the SDK version in `global.json`:

```sh
dotnet build examples/community/bytex-agent-session-breakout/BytexAgent.SessionBreakout.csproj
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- --plugins examples/community/bytex-agent-session-breakout/bin/Debug/net10.0 backtest --config examples/community/bytex-agent-session-breakout/backtest.json --output ./reports
```

`--plugins` is the global option, so it comes before `backtest`.

## Data

The synthetic catalog from the examples project: `write-sample-catalog ./catalog 5000` writes 5,000 one-minute bars of `bx-candle:v2/SIM/BTCUSDT`, 2025-01-01T00:01Z to 2025-01-04T11:20Z. The generator is deterministic, so the bars and the numbers below repeat exactly. That is three and a half days of data, which is 21 sessions. Treat the sample size as a warning, not a feature.

## Results

USDT account, 5,000 bars, from `result.json`:

| Figure | Value |
| --- | --- |
| Closed positions | 15 |
| Win rate | 60.0% (9 wins, 6 losses) |
| Final account value | 1,000,832.79 USDT, from 1,000,000.00 |
| Net PnL | +832.79 USDT (+0.08%) |
| Fees paid | 804.35 USDT |
| Max drawdown | 622.54 USDT (0.06%) |
| Profit factor | 1.78 |
| Expectancy | 55.52 USDT per trade |
| Average trade duration | 2h 06m |

Fees are 0.1% per fill on the simulated venue and they eat almost half the gross profit. Rerunning the command above reproduces every figure in the table.

## What I tried first

Two other ideas ran on the same sample and lost money, so they are not in this entry.

- A volatility squeeze release (Bollinger bands inside the Keltner channel, then a breakout): 17 closed trades, profit factor 0.57, -333 USDT.
- Buying closes below the lower Bollinger band with RSI under 30: 6 to 41 trades depending on settings, every version negative, profit factor 0.00 to 0.02.

That is a small, ugly sample of evidence. The session breakout survived it and the other two did not. On 21 sessions that is not proof of anything, and the README would be lying if it said otherwise.

## What this does not show

The catalog is synthetic, so the numbers show the mechanics and the reproducibility, not an edge on real BTCUSDT. A real check needs imported exchange minutes through `bytex catalog import-csv`, several months of data, and a look at how the strategy behaves when a session opens inside a range that never breaks. Nothing here has been tested live or in sandbox against a venue.
