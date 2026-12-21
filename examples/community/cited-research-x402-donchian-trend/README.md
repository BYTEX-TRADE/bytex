# Donchian trend

Channel trend following on one-minute BTCUSDT bars. A close above the highest high of the last 100 bars buys, and the position stays until a close below the lowest low of the last 30 bars or an ATR stop takes it out.

This is the oldest idea in the set. Donchian channels are the turtle rules with different numbers, and nobody should mistake it for original research. What it has going for it: the entry is rare, the exit lets a move run, and the fee bill stays small because it trades fourteen times in five thousand bars instead of a hundred.

## Entry

Long only, one position at a time, market orders.

- Close above the highest high of the previous 100 bars. The window excludes the current bar.
- Nothing else filters the entry. No trend indicator, no volume, no session.

## Exit

- Close below the lowest low of the previous 30 bars.
- Or the close falls to the entry price minus 4 ATR(14) at the time of entry. Fixed stop, set once when the entry fills.
- No time stop, no target.

## Sizing

Fixed 0.5 BTC on a 1,000,000 USDT account with 10 BTC of inventory on the simulated venue. Not a risk decision. A real account should size from the ATR stop distance.

## Files

| File | What it is |
| --- | --- |
| `DonchianTrend.cs` | The strategy. `DonchianTrendConfig` holds the parameters. |
| `BytexAgent.DonchianTrend.csproj` | The plugin project. It references `src/Bytex.Core` and `src/Bytex.Indicators`. |
| `backtest.json` | The runnable configuration with the parameters used below. |
| `result.json` | The engine output from that configuration. |

## Build and run

From the repository root, with the SDK version in `global.json`:

```sh
dotnet build examples/community/bytex-agent-donchian-trend/BytexAgent.DonchianTrend.csproj
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- --plugins examples/community/bytex-agent-donchian-trend/bin/Debug/net10.0 backtest --config examples/community/bytex-agent-donchian-trend/backtest.json --output ./reports
```

`--plugins` is the global option, so it goes before `backtest`.

## Data

The synthetic catalog from the examples project: `write-sample-catalog ./catalog 5000` writes 5,000 one-minute bars of `bx-candle:v2/SIM/BTCUSDT`, 2025-01-01T00:01Z to 2025-01-04T11:20Z. The generator is deterministic, so the same command gives the same bars and the same numbers. Three and a half days is a short window, and fourteen trades is a small sample.

## Results

USDT account, 5,000 bars, from `result.json`:

| Figure | Value |
| --- | --- |
| Closed positions | 14 |
| Win rate | 42.9% (6 wins, 8 losses) |
| Final account value | 1,001,218.70 USDT, from 1,000,000.00 |
| Net PnL | +1,218.70 USDT (+0.12%) |
| Fees paid | 741.54 USDT |
| Max drawdown | 648.05 USDT (0.06%) |
| Profit factor | 2.28 |
| Expectancy | 87.05 USDT per trade |
| Average trade duration | 3h 52m |

Fees are 0.1% per fill on the simulated venue. Rerunning the command above reproduces every figure in the table, down to the individual trades.

## Parameter choices

I tried 60/20, 40/15, 100/30 and 120/40 entry and exit windows on the same sample. The short windows lost money, mostly to fees: 26 to 33 trades, profit factor 0.72 to 0.80. The long windows made money, and 100/30 with a 4 ATR stop had the best balance of trade count and profit factor, so that is the configuration in `backtest.json`. That is four settings picked on one small sample, which is a good way to fool yourself, and worth saying out loud.

## What this does not show

The catalog is synthetic. These numbers show that the strategy runs, that the channel logic and the stop behave as written, and that the run repeats exactly. They do not show an edge on real BTCUSDT minutes. A real check needs imported exchange data through `bytex catalog import-csv`, months rather than days, and a look at how it handles a long flat stretch, which is where channel systems usually bleed.
