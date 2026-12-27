# Loud quiet hour

**Result: the entry FAILS. Three of its six pass marks are not met. On BTC the control, a flat hour on very thin volume, did far better per trade (+1.96 % against +0.36 %).**

Very heavy trading that leaves the price where it was means a large seller met a buyer of the same size. Stock research reports that unusually high volume tends to be followed by higher returns, because it puts an asset in front of new buyers. This tests that on one coin, one hour at a time.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Loud | this hour's volume is at least 3 standard deviations above its 720-hour average |
| Quiet price | this hour's percent change is within 0.5 standard deviations of its 720-hour average |

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the price actually filled. Exit: stop, or
168 hours after entry. No target. Size: 1 % of balance at risk between the signal candle's close and a point 8 ATR below that close,
never more than 50 % of balance. The fill can be better than the close, so the distance to the real stop is the same but its price can
differ. 24 bars of rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: an equally flat hour on unusually little volume (1 standard deviation or more below average). Everything else is the same. Buy and hold on the same data.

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
| BTC rule | 66 | +0.357 % | -1.821 % | +2.408 % | +8.69 % | 10.24 % |
| BTC control | 69 | +1.958 % | +2.306 % | +0.458 % | +21.66 % | 6.00 % |
| BTC buy and hold | | | | | +1114.5 % | 77.2 % |
| ETH rule | 74 | +1.584 % | +1.563 % | +1.603 % | +13.86 % | 5.17 % |
| ETH control | 60 | +1.628 % | +1.888 % | +0.472 % | +7.01 % | 7.20 % |
| ETH buy and hold | | | | | +2193.8 % | 81.3 % |

Marks:

- PASS 1 at least 30 BTC trades in rule and control: 66 and 69
- PASS 2 BTC average trade above zero: +0.357%
- FAIL 3 beats the control by 0.25 points: -1.601
- FAIL 4 ETH average above zero and above control: +1.584% vs +1.628%
- FAIL 5 beats the control in both halves: -1.821 vs +2.306; +2.408 vs +0.458
- PASS 6 drawdown 15% or less on both coins: 10.24% and 5.17%

The full scoring output is in `evidence/results.txt`.

Figures in `result.json`: 132 fills, 66 closed positions, `endingBalance` 108,691.26 USDT from 100,000, `totalCommissions` 1,924.27 USDT, `maxDrawdownPercent` 10.24. Amounts are in USDT.

## Weaknesses

- On BTC the rule lost 1.82 % per trade in 2020-2022 and made 2.41 % in 2023-2025: it is not stable.
- The control did better on BTC and about the same on ETH. It was not chosen as a rule beforehand, so it is reported only as a control.
- One hour of volume is a crude version of the stock-market volume effect it borrows from.
- Far behind buy and hold.

## Nearest entries

#5710 buys after a heavy selling flush, once price closes back above the previous candle's high. This one needs no fall and no recovery, only heavy volume with a flat price.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3. From the repository root, importing into an empty catalog:

```sh
dotnet test examples/community/sireadell-loud-quiet-hour/tests -c Release
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-loud-quiet-hour/strategy.json
dotnet run --project examples/community/sireadell-loud-quiet-hour/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --to 2025-12 --out ./data/loud-quiet-hour/binance --catalog ./data/loud-quiet-hour/catalog
dotnet run --project examples/community/sireadell-loud-quiet-hour/tool -c Release -- binance --symbol ETHUSDT --from 2020-01 --to 2025-12 --out ./data/loud-quiet-hour/binance --catalog ./data/loud-quiet-hour/catalog
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-loud-quiet-hour/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-loud-quiet-hour/evidence/run-control-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-loud-quiet-hour/evidence/run-control-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-loud-quiet-hour/evidence/run-main-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-loud-quiet-hour/evidence/run-main-eth.json
python examples/community/sireadell-loud-quiet-hour/evidence/score.py
```

The importer checks each monthly file against the SHA-256 Binance publishes beside it.

I first ran this on Engine 1.0.1 (`0cc833d`) and ran it again on 1.0.3 before posting. The rule came out the same. The control moved (BTC average +2.162 % before, +1.958 % now). No mark changed. All figures here are from 1.0.3.
