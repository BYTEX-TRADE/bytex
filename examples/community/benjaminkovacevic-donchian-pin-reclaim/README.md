# Donchian pin-bar reclaim

Long-only spot strategy for `SIM` `BTCUSDT` on one-minute bars. The idea is a failed breakdown: price trades through the prior Donchian low, a bullish pin bar rejects that sweep, and the close is back above the channel low. Entries are allowed only while ADX is below 22, both the channel and ADX are ready, and a 20-bar cooldown after any close has expired.

This is not a parameter change of the shipped EMA-cross example. It uses a Donchian channel with the current bar excluded, a pin-bar pattern, an ADX range filter, a cooldown, and a bracket exit.

## Market and data

- Market: `bx-market:v2/SIM/BTCUSDT`
- Candle series: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Dataset: generated sample catalog, 20,000 one-minute bars, start price 50,000, seed 7
- Starting balances: `100000 USDT` and `1 BTC`
- Account: cash, netting, `ohlcPath` bar execution

Prepare the catalog from the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

## Entry

All of the following must be true on the same bar close:

1. The bar is a bullish pin bar (`wickRatio` 0.60, `bodyMax` 0.35).
2. The bar low is at or below the Donchian lower band of the previous 24 bars.
3. The bar close is back above that lower band.
4. ADX(14) is below 22.
5. Donchian and ADX are both ready.
6. The strategy is flat.
7. At least 20 bars have passed since the previous position closed.

Size is a fixed `0.04 BTC` market buy.

## Exit and risk

- Stop: 0.8% below the fill
- Target: 2R from the entry-to-stop distance
- Time stop: 90 bars
- No trailing stop
- Cooldown: 20 bars after every close, winners included
- One position at a time

## Reproduce

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/benjaminkovacevic-donchian-pin-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/benjaminkovacevic-donchian-pin-reclaim/backtest.json --output ./reports
```

`documents validate` reported `valid (0 warnings)` on this catalog.

## Result

Figures from `result.json` of the run above. Currency is USDT unless noted. A second run reproduced the same orders, positions, ending balances, PnL, fees and drawdown. `result.json` wall-clock fields `runStarted` and `runFinished` change between runs.

| Figure | Value |
| --- | ---: |
| Bars | 20,000 |
| Period | 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z |
| Orders | 168 |
| Positions | 43 (42 closed, 1 open) |
| Win rate | 54.8% (23 winners, 19 losers) |
| USDT start | 100,000.00 |
| USDT end | 96,278.78999880 |
| USDT total PnL | 65.21919880 |
| USDT realized PnL | 50.49319880 |
| USDT unrealized PnL | 14.72600000 |
| USDT fees | 229.04080120 |
| USDT max drawdown | 103.31136040 |
| BTC start | 1.00 |
| BTC end | 1.04 |

USDT cash falls because the open long is paid for in USDT. The BTC balance rises by the open `0.04 BTC`. Profit is not the claim of this entry; the claim is that the rules, data and figures can be rerun.

Raw backtest profit on a seeded random walk is not evidence of a live edge.
