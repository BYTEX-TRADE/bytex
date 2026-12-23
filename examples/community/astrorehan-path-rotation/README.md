# Weekly rotation by signed path efficiency

Does waiting for broad participation help a two-position portfolio? This example ranks six Binance spot markets by the fraction of daily price movement that survives as net progress. The same rules can sit in USDT for an entire week even if one asset has a strong trend.

## Rules

1. Use completed daily candles for ETH, BNB, LTC, XRP, ADA and LINK quoted in USDT. This order resolves exact ties. The timestamp is the next midnight UTC. Wait for all six closes before making a decision. Ignore revisions and duplicates. A missing daily frame triggers a request to flatten and rebuild history when the gap is observed.
2. Each Monday at 00:00 UTC take the signed change over 60 days and divide by the sum of the 60 absolute daily changes. A flat series scores zero. For example, a path of 10, 13, 12, 15 has net progress 5 over distance 7. A smooth rise can outrank a larger but less consistent rally.
3. Require three or more positive scores. Select the top two if that condition holds. Otherwise target cash. Execute at the next complete daily close, one day after ranking. Retain existing winners without resizing and sell dropped names before buying replacements.
4. Start with 10,000 USDT. Spend up to 1,500 USDT per new entry at base cost, rounded down to the simulated size step. The 30% initial budget limits entry spending. It does not cap subsequent market value or losses. There is no leverage, shorting, stop order, cash yield or midweek intervention. Liquidate at the final timestamp.

Simulation assumptions are a cash account, OHLC path, 1% bar volume participation, one adverse price tick per fill, seed 42 and 15 bp fees on each side. The stress run keeps sizing fixed at the base cost assumption and charges 50 bp. Fixed tick sizes and quantity steps for this model are in `Catalog.cs`. These are historical simulations with no order-book or queue reconstruction.

## Results and limitations

The reference is BYTEX 1.0.1 at `0cc833d` on Linux x64 with SDK 10.0.116. Each block starts flat with prior bars for warm-up. Boundaries are 00:00 UTC. Figures are cumulative and net of fees.

| Decision interval | Closed positions | Ending USDT | Return | Peak-to-trough drawdown |
|---|---:|---:|---:|---:|
| Apr 2020 – Jan 1, 2024 | 76 | 31,813.16 | 218.13% | 13.48% |
| Jan 1, 2024 – Nov 30, 2026 | 54 | 16,380.55 | 63.81% | 15.15% |
| Same interval with 50 bp fees | 54 | 15,791.23 | 57.91% | 15.37% |
| Same interval requiring just one positive score | 57 | 13,669.91 | 36.70% | 20.05% |

The saved report has 108 fills, 21 profitable positions and 33 losses, 252.56375037 USDT fees, and no remaining positions. The largest winner, ADA, contributed 3,126.07 USDT. Subtracting the two largest winning contributions leaves 11.29% on initial equity. This diagnostic does not rerun the strategy. The continuous equity curve gained 40.12% in 2024 and 17.04% in 2025, then lost 0.12% through the November 2026 boundary.

**Selection matters.** This is exploratory. Several signal families and lookbacks were screened on 2020–2023. Signed efficiency started as a comparison for a record-count rule and became the candidate after reviewing the later period. The later period is therefore not a blind validation. The universe also suffers from survivorship bias. Most gains came from a few trends. The results do not predict future performance.

### Independent checks

The Python diagnostic uses fractional quantities and closing marks without the extra tick. Its base return is 63.85%. Simultaneously buying 500 USDT of each asset at the first execution close and holding to the end with the rest in cash returned −3.22% with 34.11% drawdown. The two portfolios have the same initial spending budget but different time in the market.

Across seven weekday choices, the rotation returned 36.87% to 82.51%. Omitting one market at a time left returns between 42.42% and 74.17%. Changing the window to 45 or 75 days reduced returns to 20.71% or 24.44%. An additional one-day delay returned 58.89%.

An exploratory transfer to ATOM, DOGE, ETC, TRX, XLM and ZEC used the same dates. It returned 84.23% versus 128.19% passive. Leaving out DOGE, TRX or ZEC individually made the transfer lose money. This second set shares market conditions with the first, and the test demonstrates sensitivity to market selection.

## Reproduce

From the repository root with .NET 10 and Python 3.10+, start with fresh catalog directories. The [Binance spot kline API](https://github.com/binance/binance-spot-api-docs/blob/master/rest-api.md#klinecandlestick-data) supplies each completed UTC day from January 1, 2020 through November 30, 2026. The downloader checks timestamps and the SHA-256 manifest for 2,526 rows per market. No keys are used.

```sh
set -eu
ex=examples/community/astrorehan-path-rotation
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex" -c Release -m:1 -warnaserror
python3 "$ex/fetch.py"
for bp in 15 50; do
  dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj" "$ex/obj/cat$bp" "$bp"
done
python3 "$ex/run.py"
python3 "$ex/verify.py"
python3 "$ex/sensitivity.py"
python3 "$ex/fetch.py" --transfer
python3 "$ex/sensitivity.py" "$ex/obj/transfer"
```

To reproduce just the reference run after setup:

```sh
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" backtest --config "$ex/backtest.json" --output "$ex/obj/test"
```

The full runner also repeats the test, reverses feed order, and replays the development, high-cost and relaxed-participation controls. The verifier independently reconstructs the date, instrument and side of every expected fill, checks the cash ledger to within a cent, and rejects a report with unfilled orders, strategy faults or open positions. The repeated and reversed runs must match the saved report after removing only the run ID and three timing fields.
