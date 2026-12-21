# Supertrend pullback

Buys a pullback inside an uptrend on one-minute BTCUSDT bars. The trade idea: in a market that is trending up, a short dip that recovers is cheaper to enter than the breakout that started the trend, and the Supertrend line tells you quickly when the trend is over.

## Entry

Long only, one position at a time, market orders.

- Supertrend(10, 4.0) points up. The multiplier is 4 instead of the usual 3 because one-minute bars in the sample data flip the default line constantly.
- RSI(14) has to dip below 40 and then close back at or above 40 while Supertrend is still up. The dip is the pullback; the recovery is the trigger.

Nothing happens while flat and no setup is live. There is no short side.

## Exit

Whichever comes first:

- Supertrend flips down.
- The close falls to the entry price minus 3 ATR(14) at the time of entry. The stop is set once, when the entry fills, and never trails.
- The position has been open 240 bars.

## Sizing

Fixed 0.5 BTC per trade. The starting account is 1,000,000 USDT and 10 BTC on the simulated venue, so size is not a risk decision here. A real account would want the ATR stop distance and the account size to set the quantity, and that is not in this version.

## Files

| File | What it is |
| --- | --- |
| `SupertrendPullback.cs` | The strategy. `SupertrendPullbackConfig` holds the parameters, the class holds the logic. |
| `StarryuB.SupertrendPullback.csproj` | The plugin project. It references `src/Bytex.Core` and `src/Bytex.Indicators`. |
| `backtest.json` | The runnable configuration: SIM venue, the sample catalog, and the parameters used for the numbers below. |
| `result.json` | The engine output from that configuration. |

## Build and run

From the repository root, with the .NET SDK the repository pins in `global.json`:

```sh
dotnet build examples/community/cited-research-x402-supertrend-pullback/StarryuB.SupertrendPullback.csproj
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- --plugins examples/community/cited-research-x402-supertrend-pullback/bin/Debug/net10.0 backtest --config examples/community/cited-research-x402-supertrend-pullback/backtest.json --output ./reports
```

`--plugins` is the global option and it goes before `backtest`. The build output directory is what the flag points at.

## Data

The run uses the synthetic catalog the examples project writes: `write-sample-catalog ./catalog 5000` gives 5,000 one-minute bars of `bx-candle:v2/SIM/BTCUSDT`, from 2025-01-01T00:01Z to 2025-01-04T11:20Z. The generator is deterministic, so the same command produces the same bars and the same numbers. No market data subscription is needed to check this.

## Results

From `result.json`, USDT account, 5,000 bars:

| Figure | Value |
| --- | --- |
| Closed positions | 20 |
| Win rate | 45.0% (9 wins, 11 losses) |
| Final account value | 1,001,051.63 USDT, from 1,000,000.00 |
| Net PnL | +1,051.63 USDT (+0.11%) |
| Fees paid | 1,063.93 USDT |
| Max drawdown | 588.42 USDT (0.06%) |
| Profit factor | 1.81 |
| Expectancy | 52.58 USDT per trade |
| Average trade duration | 1h 54m |

The simulated venue charges 0.1% per fill, and the fees are larger than the net profit. Before fees the strategy made about 2,115 USDT on 20 trades; after fees it kept half. That is the honest headline: this trades too often for the fee level to be comfortable.

Rerunning the command above reproduces every figure in the table.

## What this does not show

The sample catalog is synthetic. The numbers prove the logic runs, the stops fire, and the results are reproducible. They say nothing about whether a pullback into a Supertrend has an edge on real BTCUSDT minutes. A real check needs imported exchange bars through `bytex catalog import-csv` and a walk through several months, including the parts of the sample where the market chops.

There is also no test project for the strategy. The engine's tests cover the indicators; this entry is a strategy and a configuration, and the backtest is the evidence.
