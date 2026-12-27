# Near miss low

**Result: the entry FAILS. Four of its six pass marks are not met. On BTC the average trade was about zero (-0.010 R, -0.11 % net) and the rule did worse than simply touching the old low.**

A long-only hourly rule that buys when price falls towards an old low, stops just short of it and turns.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Old low | lowest low of the previous 120 bars, more than 24 bars old |
| Fresh approach | this bar's low is below every low of the previous 24 bars |
| Near miss | this bar's low is above the old low by more than 0 and at most 0.25 ATR(14) |
| Turn | close above the bar's typical price, which is the same as closing in the upper half of the bar |
| Entry | all true and flat: market buy at the close |
| Stop | old low less 0.5 ATR(14) |
| Target | 2 times the starting risk |
| Time stop | 24 bars |
| Size | 1 % of balance at risk, measured from the signal candle's close to the stop, never more than 50 % of balance |

The stop is a fixed price. The size is worked out from the close, and a market order on candle data does not fill exactly at the close, so the
risk actually taken differs a little from 1 %.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fill price,
0.1 % fee per fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and
drawdown are the engine's own and do not include the further slippage).

Controls, with only the gap changed: **touched** (gap -0.25 to 0 ATR: reached the old low) and **further** (0.25 to 0.5 ATR:
turned well above it). Buy and hold on the same data.

Pass marks, all six needed, no tuning afterwards. R is a trade's net result divided by its starting risk.

1. At least 40 closed BTC trades in each arm.
2. Base arm: average R above zero.
3. Base arm beats both neighbours on average R and on the average price change 24 bars after the signal.
4. Marks 2 and 3 hold in 2020-2022 and in 2023-2025 separately.
5. Base arm's largest fall in equity under 15 %.
6. Mark 3 comes out the same way on ETHUSDT with no setting changed.

## Results

| Coin and arm | Trades | Avg net per trade | Avg R | 24-bar change | Return | Max drawdown |
| --- | --- | --- | --- | --- | --- | --- |
| BTC base | 32 | -0.114 % | -0.010 | -0.66 % | +1.79 % | 5.59 % |
| BTC touched | 23 | +0.421 % | +0.109 | +1.76 % | +4.57 % | 2.79 % |
| BTC further | 41 | -0.321 % | -0.184 | -0.51 % | -4.89 % | 10.15 % |
| ETH base | 29 | -0.537 % | -0.134 | +1.07 % | -3.59 % | 7.63 % |
| ETH touched | 14 | -1.595 % | -0.734 | +1.02 % | -7.68 % | 7.68 % |
| ETH further | 34 | -0.544 % | -0.207 | +1.08 % | -2.89 % | 8.27 % |
| BTC buy and hold | | | | | +1114.5 % | 77.2 % |
| ETH buy and hold | | | | | +2193.8 % | 81.3 % |

Marks: 1 fail, 2 fail, 3 fail, 4 fail, 5 pass, 6 pass (both coins agree that the near miss is not special).

The full scoring output is in `evidence/results.txt`.

Figures in `result.json`: 64 fills, 32 closed positions, `endingBalance` 101,785.77 USDT from 100,000, `totalCommissions` 2,939.53 USDT, `maxDrawdownPercent` 5.59. Amounts are in USDT.

## Weaknesses

- Too few trades: 23 to 41 per arm over six years, so the differences between arms are within chance.
- The return is positive on BTC while the average net per trade is negative, because trades are sized by risk and the further slippage is taken only in the per-trade figure.
- Far behind buy and hold.

## Nearest entries

#6056 buys a low that is swept and reclaimed, #3069 waits for a dip under a channel to recover. This one wants the opposite: the old low must not be reached.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3. From the repository root, importing into an empty catalog:

```sh
dotnet test examples/community/sireadell-near-miss-low/tests -c Release
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-near-miss-low/strategy.json
dotnet run --project examples/community/sireadell-near-miss-low/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --to 2025-12 --out ./data/near-miss-low/binance --catalog ./data/near-miss-low/catalog
dotnet run --project examples/community/sireadell-near-miss-low/tool -c Release -- binance --symbol ETHUSDT --from 2020-01 --to 2025-12 --out ./data/near-miss-low/binance --catalog ./data/near-miss-low/catalog
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-near-miss-low/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-near-miss-low/evidence/run-base-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-near-miss-low/evidence/run-base-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-near-miss-low/evidence/run-further-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-near-miss-low/evidence/run-further-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-near-miss-low/evidence/run-touched-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-near-miss-low/evidence/run-touched-eth.json
python examples/community/sireadell-near-miss-low/evidence/score.py
```

The importer checks each monthly file against the SHA-256 Binance publishes beside it.

I first ran this on Engine 1.0.1 (`0cc833d`) and ran it again on 1.0.3 before posting. Every figure came out the same. All figures here are from 1.0.3.
