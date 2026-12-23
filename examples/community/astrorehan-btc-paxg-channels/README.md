# BTC and tokenized gold with independent breakout votes

Can two simple trend rules reduce portfolio drawdowns across a crypto selloff and a gold rally? This C# example trades Binance BTCUSDT and PAXGUSDT spot. PAXG is a token with its own liquidity and issuer risks. USDT is the accounting unit and earns no interest.

## Decisions

Each market has its own strategy instance and three votes. Each new UTC daily close sets a vote long if it exceeds every close in the preceding entry window, or flat if it falls below every close in the preceding exit window. Equality leaves the vote unchanged. The pairs of entry/exit lengths in days are 20/10, 55/20 and 90/30. The current observation never contributes to its own threshold. Votes start flat. The configuration supplies 100 days of prior data to fill the windows before the first vote.

Two long votes target a position. The strategy acts one **full daily bar later** using the new closing price to size a market order. Fewer than two votes request a full exit with the same delay. Either, both or neither market can be held. A gap requests a close and resets the windows. Revisions and repeated timestamps are ignored. The final timestamp liquidates any remaining position.

Entry budgets are 2,000 USDT for BTC and 4,000 for PAXG out of 10,000 USDT. Each order reserves 15 basis points for costs and a price tick before rounding down. No resizing, shorting or leverage. This limits initial spending, not subsequent market value or loss. Both markets use fixed simulation assumptions, a 0.01 USDT tick, quantity steps of 0.00001 BTC and 0.0001 PAXG and a 5 USDT minimum. The engine uses an OHLC path, 1% bar participation, one tick of adverse slippage and seed 42. Fees are modeled at 15 bp per fill. The 50 bp stress test keeps order sizing unchanged.

## Historical checks

BYTEX 1.0.1 at `0cc833d`, .NET SDK 10.0.116 on Linux. Periods start flat with independent histories. Dates are UTC decision boundaries, ending at 00:00 on the last date. Returns are cumulative. Drawdown is measured on daily marks.

| Period | Closed trades | Wins | Final USDT | Return | Maximum drawdown |
|---|---:|---:|---:|---:|---:|
| Development, 1 Mar 2021 – 31 Dec 2023 | 19 | 9 | 11,244.47 | 12.44% | 9.77% |
| Test, 1 Jan 2024 – 30 Nov 2026 | 23 | 10 | 12,599.63 | 26.00% | 5.96% |
| Same test, 50 bp per fill | 23 | 10 | 12,128.56 | 21.29% | 6.67% |

The saved test has 46 fills, 201.88579358 USDT of fees and no open positions. PAXG accounts for 1,905.74 of 2,599.63 USDT of net gains. Removing the largest winner's contribution leaves 17.79% on starting capital. That subtraction is a concentration diagnostic.

The design was selected after exploring weekly rotation, single-channel breakouts and vote variations in development. The test period is historical, with only 23 closed trades. A separately computed passive position spending 2,000 and 4,000 USDT at the first executable close, holding the rest in cash and paying 15 bp on entry and exit returned 39.55% with a 28.04% drawdown. It earned more and carried more risk. The passive calculation allows fractional units and omits the one-tick penalty. A shorter set of vote windows lost money in development. None of these results guarantees future performance.

## Reproduction

Use a clean checkout of the engine at the commit above. Copy this folder to `examples/community/astrorehan-btc-paxg-channels`. Run the following from the repository root with .NET 10 and Python 3. The catalog directories must be absent on first run. Keep them for subsequent replays.

```sh
set -eu
ex=examples/community/astrorehan-btc-paxg-channels
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex" -c Release -m:1 -warnaserror
python3 "$ex/fetch.py"
for bp in 15 50; do
  dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj" "$ex/obj/cat$bp" "$bp"
done
python3 "$ex/run.py"
python3 "$ex/verify.py"
```

The downloader uses the [Binance public spot kline endpoint](https://github.com/binance/binance-spot-api-docs/blob/master/rest-api.md#klinecandlestick-data) with daily intervals from 1 Sep 2020 through 30 Nov 2026. It checks each daily boundary, then verifies the two 2,282-row CSVs against `sha256.txt`. The catalog labels bars by the next midnight. Only the downloader needs access to the market data service.

To run just the saved test after building the catalog:

```sh
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" backtest --config "$ex/backtest.json" --output "$ex/obj/test"
```

The full runner also repeats the test, reverses feed and strategy order, reruns development and stresses fees. The independent verifier derives every expected fill date and side from the CSVs, checks the final cash ledger to one cent, compares the repeated report except for run ID and wall-clock fields, and checks the economic fills after reordering.
