# Half kept

A long-only C# strategy for hourly spot candles. It waits for an unusually strong hour, buys when the price comes back to
that hour's close, and stays only while the market keeps at least half of the hour's gain.

**The result is negative.** The rule made money on the two coins and four years it was chosen on. On six coins it had never
seen, one shared account of 100,000 USDT ended at **64,862.14 USDT (-35.14%)** after fees. The average trade returned +3.5 bp
with a t statistic of 0.20, which cannot be told apart from zero. Do not trade it. It is submitted as a complete,
checkable test of a popular idea: buy strength on the retest, with the stop at half of the move.

## Rules

Market: Binance spot, 1-hour candles of BNB, XRP, LTC, ADA, LINK and SOL against USDT.

| Step | Rule | Parameter |
| --- | --- | --- |
| Jump | The hour's return is more than 3 standard deviations above the mean of the last 100 hourly returns, its own included | `jump`, `window` |
| Entry | A post-only limit buy one tick under the close of the jump. Cancelled after 3 bars without a fill | `entryBars` |
| Stop | A stop-market order at the midpoint between the open and the close of the jump, placed as soon as the entry fills | |
| Time exit | Sell at the market at the close of the 72nd bar, the entry bar included | `maxBars` |
| Size | A stop-out costs 0.5% of the free balance before fees and slippage. A position is at most 50% of the free balance | `riskPercent`, `capPercent` |

Each coin holds one position at a time. There is no profit target, trailing stop or short side.

If the bar that fills the entry keeps falling, the stop is already behind the market and the venue refuses it. The strategy
then sells at the market at once. An early version did not, and a second derivation of the trades exposed it:
positions stayed open for three days with no stop. `crosscheck.py` is that derivation.

## Reproduce

Engine commit `0cc833d` (1.0.1), .NET SDK 10.0.405, Python 3.10 or later with no packages. No key or account is needed.
From the repository root:

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/tomiyato-half-kept -c Release
python examples/community/tomiyato-half-kept/reproduce.py
python examples/community/tomiyato-half-kept/crosscheck.py
```

`reproduce.py` downloads 640 monthly archives from `data.binance.vision`, checks each against the SHA-256 that Binance
publishes, and checks each merged CSV against the digest in the script. It then builds the catalog, runs all 21 backtests
below and compares the main one with `result.json`. The backtests took about five minutes on a laptop, plus the download.
Everything goes to `./half-kept-work`.

Once the catalog exists, the submitted configuration also runs on its own:

```sh
dotnet run --project src/Bytex.Cli -c Release -- --plugins examples/community/tomiyato-half-kept/bin/Release/net10.0 backtest --config examples/community/tomiyato-half-kept/backtest.json --output ./reports
```

## Main run

`backtest.json`: 2020-10-01 to 2026-12-01 UTC, one cash account of 100,000 USDT, 0.1% fee on every fill, `ohlcPath`, and
`probFillOnLimit` 0, so that a limit order fills only when the price goes through it. The run uses no random seed.

| Figure | Value |
| --- | ---: |
| Final balance | 64,862.14 USDT |
| Maximum drawdown | 73.11% |
| Fees | 119,257.64 USDT |
| Fills | 3,986 |
| Closed positions | 1,980 |
| Won | 16.3% |
| Average win / average loss | 2,587.49 / 525.59 USDT |
| Profit factor | 0.96 |

| Entry year | Trades | Average return | t |
| --- | ---: | ---: | ---: |
| 2020, from October | 97 | +74.0 bp | 1.02 |
| 2021 | 323 | +101.8 bp | 1.63 |
| 2022 | 299 | -72.6 bp | -2.09 |
| 2023 | 324 | +6.0 bp | 0.23 |
| 2024 | 314 | +24.6 bp | 1.12 |
| 2025 | 291 | -14.6 bp | -0.41 |
| 2026, to November | 332 | -51.0 bp | -1.29 |
| All | 1,980 | +3.5 bp | 0.20 |

Returns are after fees and every trade has equal weight. The t statistic groups trades by calendar month, because these coins
jump together. The account lost money although the average trade did not: the size depends on the stop distance and the
balance, so trades do not weigh the same in the account.

## Other runs

| Run | Return | Max drawdown | Average trade |
| --- | ---: | ---: | ---: |
| BNB alone | -4.57% | 27.96% | +4.9 bp |
| XRP alone | -36.87% | 59.15% | -24.3 bp |
| LTC alone | +8.95% | 29.15% | -4.2 bp |
| ADA alone | -26.59% | 43.37% | -11.7 bp |
| LINK alone | +15.79% | 26.04% | +17.5 bp |
| SOL alone | +21.50% | 21.83% | +45.6 bp |
| BTC 2019-2022, used to choose the rule | +24.09% | 22.23% | +29.1 bp |
| ETH 2019-2022, used to choose the rule | +118.22% | 9.28% | +104.8 bp |
| BTC 2023 to November 2026 | -11.30% | 26.48% | -11.3 bp |
| ETH 2023 to November 2026 | +9.36% | 21.53% | +10.6 bp |
| Six coins, fee doubled to 0.2% | -74.54% | 88.16% | -16.6 bp |
| Six coins, `lowFirst` or `highFirst` | -35.14% | 73.11% | +3.5 bp |
| Six coins, `tickSizePath` | -9.63% | 64.90% | +10.9 bp |
| Six coins, jump 2.5 / 3.5 | -61.67% / -4.16% | 83.00% / 51.96% | -0.2 / +6.2 bp |
| Six coins, entry waits 1 / 12 bars | -31.85% / -36.91% | 71.87% / 73.94% | +3.8 / +1.8 bp |
| Six coins, at most 24 / 168 bars | -78.68% / +9.74% | 83.96% / 63.93% | -27.8 / +27.1 bp |

The 168-bar variant ends above its start. It was looked at after the test, together with the others, and it still fell by
64% on the way. It is not evidence for the rule.

`ohlcPath` jumps between the four prices of a bar, so a position that has to leave inside its entry bar is sold at the low.
`tickSizePath` walks between them and gives better exits, though the Engine falls back to the jump on bars that would take
more than 10,000 steps. The true cost lies nearer to the second. Both lose money.

## How the rule was chosen

The order below is my own record. Nothing in this directory can prove it.

1. Two ideas failed on BTC and ETH in 2019-2022 and were dropped: buying a crash after some quiet hours, and waiting several
   hours after a jump before buying.
2. Buying the jump at the market with the stop at its midpoint looked good in those years. It was the best family among 48
   settings tried on two coins, so part of that was luck.
3. On BTC from 2023 that version lost 8% in the Engine. I replaced the market order with a limit order after comparing 24
   settings on 2019-2022 only. BTC and ETH from 2023 were already seen by then, so they are a second look and not a test.
4. I fixed the rule, the six coins, their dates and the pass mark (an average above zero with t above 2) before computing
   anything on those coins. The rule did not pass.
5. After the first run on the six coins I changed their instrument files and nothing else. The Engine rounds imported candles
   to the instrument's tick, and today's ticks are coarser than the prices of 2020 and 2021. A SOL price near 2 USDT lost two
   digits. The files now carry the finest step found in each archive. The result moved from -61.34% to -35.14%.

## The second derivation

`crosscheck.py` computes the trades from the CSV files with its own code and no Engine. All 1,980 entries match in hour and
price, and 1,961 exits match in hour. In the other 19 trades the Engine finishes later, never earlier. The Engine lets an
order take at most 10% of a bar's volume, which the script does not model.

## Limits

- The six coins were picked in 2026 and still trade today. Coins that disappeared are missing, which flatters the result.
- The instrument files use one price step for all years, and the size rules of December 2026.
- Hourly candles do not show the order of prices inside the hour, the spread or the queue in front of a limit order.
- The first 100 hours of each run only fill the window.
- The strategy does not save its state. After a restart it would not recognise an open position's age or stop.
- An exit placed from `OnOrderFilled` would hit [issue 3991](https://github.com/BYTEX-TRADE/bytex/issues/3991), which drops
  the loss from the equity curve and understates the drawdown. This strategy places its stop from `OnPositionOpened`, and the
  drawdowns above are not affected.

## Files

| File | Content |
| --- | --- |
| `HalfKept.cs`, `HalfKept.csproj` | The strategy and its plugin |
| `backtest.json` | The main run |
| `result.json` | The Engine's result of that run. Five long lists (accounts, equity curves, orders, fills, positions) are replaced by their SHA-256, because they make up nearly all of a 19 MB file. `reproduce.py` checks the digests |
| `*.instrument.json` | Instrument definitions from Binance's public API on 26 December 2026, with a 0.1% fee and the price step described above |
| `reproduce.py`, `crosscheck.py` | Data, all runs and both checks |

The strategy, the scripts and this text were written with Claude Code. All figures come from runs on my own machine.
