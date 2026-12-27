# Held firm

**Result: the entry FAILS. Three of its six pass marks are not met. BTC made only 20 trades, and its average trade (+0.35 %) was worse than the control that also fell (+0.51 %).**

When a large coin is sold hard and its partner does not follow, somebody is willing to take the other side of the selling in that partner. The guess is that this demand is still there over the next three days.

## Rules (1 hour candles, spot, long only, cash account)

| Part | Rule |
| --- | --- |
| Partner falls | the other coin's 24-hour change is at least 2 standard deviations below its 720-hour average |
| Held firm | this coin's 24-hour change is no worse than 1 standard deviation below its own 720-hour average |

The BTC test trades BTC and reads ETH. The ETH test trades ETH and reads BTC.

Order: a limit buy at the signal candle's close, cancelled after one bar. Stop: 8 ATR(24 hours) below the price actually filled. Exit: stop, or
72 hours after entry. No target. Size: 1 % of balance at risk between the signal candle's close and a point 8 ATR below that close,
never more than 50 % of balance. The fill can be better than the close, so the distance to the real stop is the same but its price can
differ. 24 bars of rest after any close. One position.

## Test, fixed before the first run

BTCUSDT and ETHUSDT spot, Binance public archive, 2020-01-01 to 2025-12-31. Costs: the engine's own bar fills, 0.1 % fee per
fill, and a further 0.05 % slippage per fill taken off each trade by the scoring script (equity return and drawdown are the
engine's own and do not include the further slippage).

Control: the same partner fall, but this coin fell too (1 standard deviation or worse). Everything else is the same. Buy and hold on the same data.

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
| BTC rule | 20 | +0.349 % | -1.655 % | +1.428 % | +1.48 % | 3.04 % |
| BTC control | 139 | +0.506 % | -0.033 % | +1.007 % | +2.17 % | 8.28 % |
| BTC buy and hold | | | | | +1114.5 % | 77.2 % |
| ETH rule | 28 | +0.635 % | -0.149 % | +1.070 % | +3.38 % | 3.12 % |
| ETH control | 136 | -0.035 % | -0.479 % | +0.395 % | -2.61 % | 11.52 % |
| ETH buy and hold | | | | | +2193.8 % | 81.3 % |

Marks:

- FAIL 1 at least 30 BTC trades in rule and control: 20 and 139
- PASS 2 BTC average trade above zero: +0.349%
- FAIL 3 beats the control by 0.25 points: -0.156
- PASS 4 ETH average above zero and above control: +0.635% vs -0.035%
- FAIL 5 beats the control in both halves: -1.655 vs -0.033; +1.428 vs +1.007
- PASS 6 drawdown 15% or less on both coins: 3.04% and 3.12%

The full scoring output is in `evidence/results.txt`.

Figures in `result.json`: 40 fills, 20 closed positions, `endingBalance` 101,484.66 USDT from 100,000, `totalCommissions` 593.76 USDT, `maxDrawdownPercent` 3.04. Amounts are in USDT.

## Weaknesses

- Only 20 BTC trades in six years. No conclusion about the BTC effect is possible from that.
- On BTC the rule lost 1.66 % per trade in 2020-2022 and made 1.43 % in 2023-2025, so the average hides two opposite periods.
- The ETH result beats its control, but ETH was the second check, not the main test.
- Returns of a few percent over six years are far behind buy and hold.

## Nearest entries

#5129 quotes ETH on two exchanges from the gap between them, and #3339 buys AVAX while it outruns BTC in an uptrend. This one buys only when the partner is sold hard and this coin is not.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3. From the repository root, importing into an empty catalog:

```sh
dotnet test examples/community/sireadell-held-firm/tests -c Release
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-held-firm/strategy.json
dotnet run --project examples/community/sireadell-held-firm/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --to 2025-12 --out ./data/held-firm/binance --catalog ./data/held-firm/catalog
dotnet run --project examples/community/sireadell-held-firm/tool -c Release -- binance --symbol ETHUSDT --from 2020-01 --to 2025-12 --out ./data/held-firm/binance --catalog ./data/held-firm/catalog
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-held-firm/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-held-firm/evidence/run-control-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-held-firm/evidence/run-control-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-held-firm/evidence/run-main-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-held-firm/evidence/run-main-eth.json
python examples/community/sireadell-held-firm/evidence/score.py
```

The importer checks each monthly file against the SHA-256 Binance publishes beside it.

I first ran this on Engine 1.0.1 (`0cc833d`) and ran it again on 1.0.3 before posting. The rule came out the same. The control moved slightly (BTC average +0.523 % before, +0.506 % now). No mark changed. All figures here are from 1.0.3.
