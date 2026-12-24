# Pullback depth

"Buy the dip in an uptrend" leaves out how big a dip. This strategy measures it: the distance from the 30-bar high to the close, in ATRs. Under 3 ATR it is noise, over 5 ATR the trend may be breaking. In between, it waits for the pullback to settle and then buys the first close above the previous candle's high.

Market: ETH/USDT spot on Binance. Timeframe: 4 hours. Long only, one position at a time.

## Rules

Everything is read on a candle close.

**Entry**, when all of these hold on the same close:

1. Uptrend: the 50-bar EMA is above the 200-bar EMA, and the 200-bar EMA is higher than it was 30 bars ago.
2. Depth: the close has been 3 to 5 ATR (14 bars) under the 30-bar high for at least 3 candles in a row, this one included.
3. Turn: the close is above the previous candle's high.
4. No position closed at a loss in the last 6 candles.

**Exit**, whichever comes first:

- Stop: 1.5 ATR under the lowest low of the last 5 candles, as it stood at entry.
- Target: 3 times the distance from the entry price to the stop.
- Trend gone: the 50-bar EMA is under the 200-bar EMA at a close.
- Time: 60 candles, which is 10 days.

**Size.** The distance to the stop is worth 1 % of the balance, capped at 95 % of the balance.

**Risk.** Stop and target are orders resting at the venue from the moment the entry fills, and the stop never moves.

## Run it

From the repository root. The engine is commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (`main`, two commits after `v1.0.1`).

```sh
./examples/community/apexweb-adam-pullback-depth/prepare-data.sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/apexweb-adam-pullback-depth/strategy.json --catalog data/apexweb-adam-pullback-depth/catalog
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/apexweb-adam-pullback-depth/backtest.json --output ./reports
```

The run writes `reports/apexweb-adam-pullback-depth/result.json`. Three of its fields hold wall-clock times; without them, every run gives the same bytes:

```sh
jq 'del(.runStarted,.runFinished,.elapsedSeconds)' reports/apexweb-adam-pullback-depth/result.json | sha256sum
# c5bbbb71efbc9899d2b33db64db619e7160f3fca8e82eda7168dde384fc36d22
```

## Data

- Source: Binance spot ETHUSDT 4-hour candles, the monthly archives on `data.binance.vision`. They are public and need no account.
- Period: January 2020 to November 2026, 83 files, 15,155 candles. Binance has one hole in it, on 19 February 2020, and the script leaves it as it is.
- `prepare-data.sh` checks each archive against the checksum Binance publishes, then checks the merged `bars.csv` against SHA-256 `7e8ec0c02dc671e42fdb6d894178c6a3cf14d46ac2f5ef037398b90ea626dbff`.
- Each candle is stamped with its close time. The script writes the instrument definition, with the tick, lot, minimum and fee values used here, so nothing depends on what the exchange lists today.

## Assumptions

- A cash account with 10,000 USDT. No borrowing, no short side.
- Fees of 0.1 % on every fill, maker and taker.
- A market order placed on a candle close fills halfway from that close to the candle's high for a buy, or its low for a sell. This is the engine's own estimate.
- One order may take at most 10 % of a candle's volume. Latency is zero. Resting stop and limit orders fill at their own price when a candle reaches it, so stops carry no slippage here, which is kinder than a real market. The fill model's seed is 42, though no random draw changes this run.
- When a rule closes a position at a candle close, its resting orders are cancelled and the strategy is ready to enter again one candle later.

## Results

`result.json` is the full period. The two halves come from the same files with `start` or `end` in `backtest.json` set to `2024-01-01T00:00:00Z`; each starts again with 10,000 USDT.

| | 2020 to 2023 (tuned) | 2024 to Nov 2026 (held back) | Full period |
| --- | --- | --- | --- |
| Final account value | 11,203.18 USDT | 10,883.46 USDT | 12,168.42 USDT |
| Return | 12.03 % | 8.83 % | 21.68 % |
| Maximum drawdown | 8.69 % | 4.63 % | 8.69 % (1,013.69 USDT) |
| Positions | 47 | 28 | 77 |
| Win rate | 45.7 % | 46.4 % | 45.5 % |
| Profit factor | 1.52 | 1.58 | 1.50 |
| Fees | 177.20 USDT | 137.04 USDT | 340.04 USDT |

The full run has 266 orders and 154 fills. The first half ends with one position still open, counted at the last close.

**How the numbers were chosen.** My first settings (depth from 2 ATR, stop 0.5 ATR, target 2R) lost 8.14 % on 2020 to 2023. I then ran 12 combinations on those years only, that one included: depth from 2 or 3, stop 0.5 or 1.5, target 2, 3 or 4. Eleven of the 12 made money, between 1.6 % and 13.7 %. The deeper minimum had the better profit factor in all six pairings and the wider stop in five of six, so I took those with the middle target, which was not the best result. I looked at 2024 onwards once, after that, and changed nothing.

What I take from it:

- Holding ether over the full period returned about 1,190 %. From 2024 on it lost 27 % while this gained 8.83 %. The strategy is a low-exposure way to trade the trend, not a replacement for owning it.
- 28 positions in the held-back years is a small sample. The profit factor there could easily be luck.
- 27 of 77 positions ended on the time limit and made 2,622 USDT between them; 11 reached the target for 3,773 USDT; 31 stops cost 3,788 USDT.
- 2022 and 2024 were losing years.
