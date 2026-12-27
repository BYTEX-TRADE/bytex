# Calm after the crash

**Result: the entry FAILS. Five of its six pass marks are met, but it made only 24 BTC trades, below the 30 fixed beforehand. The per-trade numbers favour it and cannot be trusted on so few.**

Buying in the middle of a crash means buying while forced sellers may still be active. The guess is that once the hourly swings shrink back to normal the forced part is over, and what is left of the discount is safer to take.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Hard fall | the 240-hour change is at least 1.5 standard deviations below its 2160-hour average |
| Calm again | ATR(24) crosses below ATR(168) |

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the price actually filled. Exit: stop, or
168 hours after entry. No target. Size: 1 % of balance at risk between the signal candle's close and a point 8 ATR below that close,
never more than 50 % of balance. The fill can be better than the close, so the distance to the real stop is the same but its price can
differ. 24 bars of rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: the same hard fall, bought while swings are still large (ATR(24) above ATR(168)). Everything else is the same. Buy and hold on the same data.

Pass marks, all six needed, no tuning afterwards.

1. At least 30 closed BTC trades in both the rule and the control.
2. Average net result per BTC trade above zero.
3. That average beats the control by at least 0.25 percentage points.
4. On ETH, the average net result per trade is above zero and above the ETH control.
5. The rule beats the control per trade in 2020-2022 and in 2023-2025 separately (BTC).
6. Largest fall in equity no more than 15 % on both coins.

## Results

| Coin and arm | Trades | Avg net per trade | 2020-22 | 2023-25 | Return | Max drawdown |
| --- | --- | --- | --- | --- | --- | --- |
| BTC rule | 24 | +2.148 % | +1.310 % | +2.651 % | +7.13 % | 2.86 % |
| BTC control | 53 | +1.360 % | -0.500 % | +2.581 % | +8.15 % | 4.38 % |
| BTC buy and hold | | | | | +1114.5 % | 77.2 % |
| ETH rule | 25 | +1.354 % | +5.667 % | -1.072 % | +0.22 % | 4.93 % |
| ETH control | 52 | -1.004 % | -1.370 % | -0.755 % | -3.11 % | 9.14 % |
| ETH buy and hold | | | | | +2193.8 % | 81.3 % |

Marks:

- FAIL 1 at least 30 BTC trades in rule and control: 24 and 53
- PASS 2 BTC average trade above zero: +2.148%
- PASS 3 beats the control by 0.25 points: +0.788
- PASS 4 ETH average above zero and above control: +1.354% vs -1.004%
- PASS 5 beats the control in both halves: +1.310 vs -0.500; +2.651 vs +2.581
- PASS 6 drawdown 15% or less on both coins: 2.86% and 4.93%

The full scoring output is in `evidence/results.txt`.

Figures in `result.json`: 48 fills, 24 closed positions, `endingBalance` 107,131.65 USDT from 100,000, `totalCommissions` 701.87 USDT, `maxDrawdownPercent` 2.86. Amounts are in USDT.

## Weaknesses

- 24 BTC and 25 ETH trades in six years: too few to tell an effect from luck.
- On BTC the control made more money in total (+8.15 % against +7.13 %).
- On ETH all of the profit comes from 2020-2022; 2023-2025 lost 1.07 % per trade, and the total return is only +0.22 %.
- Far behind buy and hold.

## Nearest entries

#5472 waits for a reclaim after a volume climax and #5849 for RSI to turn back up. This one ignores price and waits for the hourly swings to shrink.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3. From the repository root, importing into an empty catalog:

```sh
dotnet test examples/community/sireadell-calm-after-crash/tests -c Release
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-calm-after-crash/strategy.json
dotnet run --project examples/community/sireadell-calm-after-crash/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --to 2025-12 --out ./data/calm-after-crash/binance --catalog ./data/calm-after-crash/catalog
dotnet run --project examples/community/sireadell-calm-after-crash/tool -c Release -- binance --symbol ETHUSDT --from 2020-01 --to 2025-12 --out ./data/calm-after-crash/binance --catalog ./data/calm-after-crash/catalog
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-calm-after-crash/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-calm-after-crash/evidence/run-control-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-calm-after-crash/evidence/run-control-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-calm-after-crash/evidence/run-main-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-calm-after-crash/evidence/run-main-eth.json
python examples/community/sireadell-calm-after-crash/evidence/score.py
```

The importer checks each monthly file against the SHA-256 Binance publishes beside it.

I first ran this on Engine 1.0.1 (`0cc833d`) and ran it again on 1.0.3 before posting. The rule came out the same. The control moved slightly (BTC average +1.362 % before, +1.360 % now). No mark changed. All figures here are from 1.0.3.
