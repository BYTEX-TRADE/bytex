# Two-regime Keltner

A close outside a Keltner channel means opposite things in a trend and in a quiet market. This strategy lets ADX decide which one it is looking at, and trades each with its own entry, stop and exit. When ADX is between the two thresholds it does nothing.

**It made money on 2020 to 2023 and lost money on 2024 to 2026.** Both halves are below.

Market: BTC/USDT spot on Binance. Timeframe: 4 hours. Long only, one position at a time.

## Rules

The channel is a 20-bar average with bands at 2 ATR (10 bars). ADX and the stop's ATR use 14 bars. Everything is read on a candle close.

| | Trend | Quiet market |
| --- | --- | --- |
| Regime | ADX at 25 or more, +DI above -DI | ADX under 20 |
| Entry | Close crosses above the upper band | Close crosses back above the lower band |
| Stop | 2.5 ATR under the entry candle's close | 1.5 ATR under the entry candle's close |
| Exit | Close under the middle line | Limit order at the middle line as it stood at entry, or 18 bars, whichever comes first |

**Size.** The distance to the stop is worth 1 % of the balance, capped at 95 % of the balance.

**Risk.** The stop is an order resting at the venue from the moment the entry fills, and it never moves. The document has three phases (flat, holding a breakout, holding a reclaim), so a position taken for one reason is never closed by the other reason's rule.

## Run it

From the repository root. The engine is commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (`main`, two commits after `v1.0.1`).

```sh
./examples/community/apexweb-adam-regime-keltner/prepare-data.sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/apexweb-adam-regime-keltner/strategy.json --catalog data/apexweb-adam-regime-keltner/catalog
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/apexweb-adam-regime-keltner/backtest.json --output ./reports
```

The run writes `reports/apexweb-adam-regime-keltner/result.json`. Three of its fields hold wall-clock times; without them, every run gives the same bytes:

```sh
jq 'del(.runStarted,.runFinished,.elapsedSeconds)' reports/apexweb-adam-regime-keltner/result.json | sha256sum
# e190510a53fbebea4835671ce927cd42c4f0869061800c24279ab0d7963473a4
```

## Data

- Source: Binance spot BTCUSDT 4-hour candles, the monthly archives on `data.binance.vision`. They are public and need no account.
- Period: January 2020 to November 2026, 83 files, 15,155 candles. Binance has one hole in it, on 19 February 2020, and the script leaves it as it is.
- `prepare-data.sh` checks each archive against the checksum Binance publishes, then checks the merged `bars.csv` against SHA-256 `ca08b98a69b4605a77e1c5d9b3d1d28dfc412ee6908880db3108b1dd85ff78d1`.
- Each candle is stamped with its close time. The script writes the instrument definition, with the tick, lot, minimum and fee values used here, so nothing depends on what the exchange lists today.

## Assumptions

- A cash account with 10,000 USDT. No borrowing, no short side.
- Fees of 0.1 % on every fill, maker and taker.
- A market order placed on a candle close fills halfway from that close to the candle's high for a buy, or its low for a sell. This is the engine's own estimate.
- One order may take at most 10 % of a candle's volume. Latency is zero. Resting stop and limit orders fill at their own price when a candle reaches it, so stops carry no slippage here, which is kinder than a real market. The fill model's seed is 42, though no random draw changes this run.
- When a rule closes a position at a candle close, its resting orders are cancelled and the strategy is ready to enter again one candle later.

## Results

`result.json` is the full period. The two halves come from the same files with `start` or `end` in `backtest.json` set to `2024-01-01T00:00:00Z`; each starts again with 10,000 USDT.

| | 2020 to 2023 | 2024 to Nov 2026 | Full period |
| --- | --- | --- | --- |
| Final account value | 14,302.33 USDT | 8,957.99 USDT | 12,670.16 USDT |
| Return | 43.02 % | -10.42 % | 26.70 % |
| Maximum drawdown | 7.36 % | 14.75 % | 16.52 % (2,431.37 USDT) |
| Positions | 66 | 58 | 125 |
| Win rate | 37.9 % | 29.3 % | 33.6 % |
| Profit factor | 2.24 | 0.67 | 1.33 |
| Fees | 451.78 USDT | 378.10 USDT | 994.94 USDT |

The full run has 357 orders and 250 fills.

The channel and ADX settings are the usual textbook values; the stop distances and the 18-bar limit are my own round numbers. All were set before the first run and never changed. I looked at 2024 onwards once, after that.

What I take from it:

- Holding bitcoin over the full period returned about 728 %. This strategy is in the market far less, but it is no substitute.
- 91 of 125 positions closed on the middle-line rule and made 5,738 USDT; the 26 stops cost 3,797 USDT. The profit is a few long trends paying for many small losses, and 2023 alone brought in 3,123 USDT.
- The quiet-market side did not earn its place: 14 positions, 221 USDT lost. The trend side took 111 positions and made 2,891 USDT.
- I would not trade it as it stands. It is useful as a worked example of two rule sets kept apart by phases, and as a baseline to improve on.
