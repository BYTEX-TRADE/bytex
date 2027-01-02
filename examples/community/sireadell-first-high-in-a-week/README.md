# First high in a week

**Result: the entry FAILS. Five of its six pass marks are not met, and the guess was backwards: highs made during a run of highs did better than the first one after a quiet week, on both coins.**

A 30-day high after a quiet week is news to buyers who had stopped watching. The tenth high in a row is not. The guess is that the first one brings in more fresh demand.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| New high | the close is above the highest high of the previous 720 hours |
| First in a week | the highest high of the previous 168 hours is below that 720-hour high |

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the price actually filled. Exit: stop, or
168 hours after entry. No target. Size: 1 % of balance at risk between the signal candle's close and a point 8 ATR below that close,
never more than 50 % of balance. The fill can be better than the close, so the distance to the real stop is the same but its price can
differ. 24 bars of rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: a new 30-day close high when the 30-day high was already made within the past week (a run of highs). Everything else is the same. Buy and hold on the same data.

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
| BTC rule | 27 | -0.010 % | -0.566 % | +0.588 % | -2.62 % | 6.58 % |
| BTC control | 68 | +1.117 % | +1.250 % | +0.998 % | +17.79 % | 11.23 % |
| BTC buy and hold | | | | | +1114.5 % | 77.2 % |
| ETH rule | 32 | +1.624 % | +3.039 % | +0.208 % | +5.95 % | 4.85 % |
| ETH control | 65 | +3.396 % | +3.762 % | +2.913 % | +31.73 % | 7.10 % |
| ETH buy and hold | | | | | +2193.8 % | 81.3 % |

Marks:

- FAIL 1 at least 30 BTC trades in rule and control: 27 and 68
- FAIL 2 BTC average trade above zero: -0.010%
- FAIL 3 beats the control by 0.25 points: -1.127
- FAIL 4 ETH average above zero and above control: +1.624% vs +3.396%
- FAIL 5 beats the control in both halves: -0.566 vs +1.250; +0.588 vs +0.998
- PASS 6 drawdown 15% or less on both coins: 6.58% and 4.85%

The full scoring output is in `evidence/results.txt`.

Figures in `result.json`: 54 fills, 27 closed positions, `endingBalance` 97,381.80 USDT from 100,000, `totalCommissions` 938.46 USDT, `maxDrawdownPercent` 6.58. Amounts are in USDT.

## Weaknesses

- The rule's average BTC trade was about zero (-0.01 %) and it lost 2.62 % overall.
- The control did better. It was not chosen as a rule beforehand, so it is reported as a control result only and is not offered as a strategy.
- 27 BTC trades is a small sample.
- Far behind buy and hold.

## Nearest entries

Many entries buy a breakout, and #2295 buys nearness to the 52-week high. This one splits new highs by how long ago the last one was made.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3. From the repository root, importing into an empty catalog:

```sh
dotnet test examples/community/sireadell-first-high-in-a-week/tests -c Release
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-first-high-in-a-week/strategy.json
dotnet run --project examples/community/sireadell-first-high-in-a-week/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --to 2025-12 --out ./data/first-high-in-a-week/binance --catalog ./data/first-high-in-a-week/catalog
dotnet run --project examples/community/sireadell-first-high-in-a-week/tool -c Release -- binance --symbol ETHUSDT --from 2020-01 --to 2025-12 --out ./data/first-high-in-a-week/binance --catalog ./data/first-high-in-a-week/catalog
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-first-high-in-a-week/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-first-high-in-a-week/evidence/run-control-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-first-high-in-a-week/evidence/run-control-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-first-high-in-a-week/evidence/run-main-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-first-high-in-a-week/evidence/run-main-eth.json
python examples/community/sireadell-first-high-in-a-week/evidence/score.py
```

The importer checks each monthly file against the SHA-256 Binance publishes beside it.

I first ran this on Engine 1.0.1 (`0cc833d`) and ran it again on 1.0.3 before posting. The rule came out the same. The control moved slightly (BTC average +1.105 % before, +1.117 % now). No mark changed. All figures here are from 1.0.3.
