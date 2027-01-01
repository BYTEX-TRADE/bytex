# Quiet retest · SIM BTC/USDT spot, one-minute bars

Does the old high hold as support after an unusually active breakout?
Freeze the level and the risk unit at the breakout. A breakout alone cannot trigger a buy.

1. Use 24 completed bars plus the preceding close. Require mean true range over the final six ≤ the 24-bar simple ATR. The new close must clear the prior high by at most one ATR on volume ≥ 120% of the prior mean.
2. Within six subsequent bars require a low touching or crossing the level, a green close above it by at most one ATR and below-average volume. A close more than half an ATR below the level cancels the setup.
3. Buy once at market. Divide 100 USDT by the distance to two ATR below the level plus estimated round-trip fees (0.2% of close). Cap signal notional at 20,000 USDT and floor to six decimals. Ignore signals during pending orders.
4. Exit at market on a close at or below the higher of the initial threshold and the highest observed close since signal minus three frozen ATR, or after 60 eligible holding bars. Skip 12 bars after exit and suspend entries after a 1,000 USDT decline from peak settled USDT balance while flat. These are bar-close rules. Gaps, partial fills and slippage can exceed planned risk.

## Reproduce from a fresh repository root

Engine 3019939dab7045b6fc9102ba1a93f1e6407f760e, .NET SDK 10.0.405, Debian 13. Use empty data, plugin and report directories. Only the verification step needs Python 3.

```sh
d=examples/community/martinsmark-retest
dotnet build "$d"
dotnet build src/Bytex.Cli
mkdir -p retest-plugin
cp "$d/bin/Debug/net10.0/Retest.dll" retest-plugin/
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./retest-data 12000
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll --plugins ./retest-plugin backtest --config "$d/backtest.json" --output ./reports
python3 "$d/check.py" reports/quiet-retest/result.json
```

TestData.RandomWalkBars uses seed 7 and initial price 50,000. Synthetic UTC window 2025-01-01 00:01 through 2025-01-09 08:00. Cash netting, 100,000 USDT and zero BTC, OHLC path, default engine partial fills and 10 bp maker/taker fees. No overrides.

## Two-run check

Both runs matched on all fields except runStarted, runFinished and elapsedSeconds. 58 orders produced 77 fills and 29 closed positions (10 profitable). Final account 99,294.82710892 USDT. Maximum drawdown 792.31332306 USDT (0.7923%). Gross gain of 343.17607417 USDT was smaller than commissions of 1,048.34896525 USDT, leaving a loss of 705.17289108 USDT. The random walk tests execution and fee sensitivity. It provides no evidence of a profitable market edge.

## Independent checks on the saved replay

Before comparing with the committed result, `check.py` rebuilds USDT cash and BTC inventory from all 77 fills, including split executions. It checks each order quantity, requires nonnegative balances after every fill and verifies zero final BTC. It also scans 12,000 equity samples for the largest peak-to-trough decline. Run Python without optimization so assertions stay active.

On a fresh replay, the ledger recovered 99,294.82710892 USDT and the equity scan recovered 792.31332306 USDT of drawdown. As a negative control, replacing the first commission with zero in a temporary copy failed the fee check. These checks validate accounting and execution consistency on the synthetic input. They do not estimate future returns.
