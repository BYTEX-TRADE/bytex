# Sudden week

**Result: the entry FAILS. Five of its six pass marks are met, but on ETH the slow slides it rejects did better (+1.26 % per trade) than the sudden falls it buys (+1.08 %).**

Two weeks can lose the same amount. One slides all week, which looks like opinion changing. The other drops mostly in one day, which looks more like forced selling that ends. The guess is that only the second is worth buying.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Bad week | the 168-hour change is at least 1.5 standard deviations below its 2160-hour average |
| Sudden | the 24-hour change is at least 60 % as deep as the 168-hour change |

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the price actually filled. Exit: stop, or
168 hours after entry. No target. Size: 1 % of balance at risk between the signal candle's close and a point 8 ATR below that close,
never more than 50 % of balance. The fill can be better than the close, so the distance to the real stop is the same but its price can
differ. 24 bars of rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: the same bad week, but the last day holds less than 60 % of the fall (a slow slide). Everything else is the same. Buy and hold on the same data.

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
| BTC rule | 34 | +1.248 % | +1.246 % | +1.250 % | +4.27 % | 7.16 % |
| BTC control | 67 | +0.869 % | +0.695 % | +1.010 % | +7.50 % | 4.94 % |
| BTC buy and hold | | | | | +1114.5 % | 77.2 % |
| ETH rule | 34 | +1.083 % | +2.432 % | +0.018 % | +0.79 % | 5.31 % |
| ETH control | 63 | +1.259 % | +1.143 % | +1.331 % | +5.54 % | 4.54 % |
| ETH buy and hold | | | | | +2193.8 % | 81.3 % |

Marks:

- PASS 1 at least 30 BTC trades in rule and control: 34 and 67
- PASS 2 BTC average trade above zero: +1.248%
- PASS 3 beats the control by 0.25 points: +0.379
- FAIL 4 ETH average above zero and above control: +1.083% vs +1.259%
- PASS 5 beats the control in both halves: +1.246 vs +0.695; +1.250 vs +1.010
- PASS 6 drawdown 15% or less on both coins: 7.16% and 5.31%

The full scoring output is in `evidence/results.txt`.

Figures in `result.json`: 68 fills, 34 closed positions, `endingBalance` 104,268.32 USDT from 100,000, `totalCommissions` 865.24 USDT, `maxDrawdownPercent` 7.16. Amounts are in USDT.

## Weaknesses

- One mark failed, on the second coin, so the guess is not confirmed.
- 34 trades per coin is a small sample; the 0.38 point lead on BTC is within chance.
- The control, which has about twice the trades, made more money in total on both coins (BTC +7.50 % against +4.27 %).
- On ETH the rule's lead disappears in 2023-2025 (+0.02 % per trade).
- Far behind buy and hold.

## Nearest entries

Several entries buy a fall by how far price has stretched (#5849, #5472, #6920). This one holds the depth fixed and asks only how fast the fall came.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3. From the repository root, importing into an empty catalog:

```sh
dotnet test examples/community/sireadell-sudden-week/tests -c Release
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-sudden-week/strategy.json
dotnet run --project examples/community/sireadell-sudden-week/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --to 2025-12 --out ./data/sudden-week/binance --catalog ./data/sudden-week/catalog
dotnet run --project examples/community/sireadell-sudden-week/tool -c Release -- binance --symbol ETHUSDT --from 2020-01 --to 2025-12 --out ./data/sudden-week/binance --catalog ./data/sudden-week/catalog
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-sudden-week/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-sudden-week/evidence/run-control-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-sudden-week/evidence/run-control-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-sudden-week/evidence/run-main-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-sudden-week/evidence/run-main-eth.json
python examples/community/sireadell-sudden-week/evidence/score.py
```

The importer checks each monthly file against the SHA-256 Binance publishes beside it.

I first ran this on Engine 1.0.1 (`0cc833d`) and ran it again on 1.0.3 before posting. Every figure came out the same. All figures here are from 1.0.3.
