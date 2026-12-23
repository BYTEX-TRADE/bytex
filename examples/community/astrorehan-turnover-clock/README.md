# Turnover Clock

Does a positive trend hold up better when it takes less trading volume to move the price up than down?

This C# spot strategy tests that idea against the same trend rule with the volume filter removed. **The filter underperformed on BTC.** The more useful finding was how the engine priced the very same 36 market orders. Switching from daily to hourly bars moved the ending balance by 589.33 USDT, enough to change the sign of the result. The saved [result.json](result.json) retains the original losing daily run.

## Rule and timing

At 00:00 UTC on Monday, take the last 29 complete daily closes. Require a positive 28-day price change. For each of the 28 intervening days calculate the simple close-to-close return and estimate turnover in USDT as closing price times base volume.

1. Divide the sum of positive returns by the total turnover of up days.
2. Divide the sum of absolute negative returns by the total turnover of down days.
3. Target a long position only when the first ratio is strictly higher. Ignore flat days. Stay in cash if either group is empty.

The ratios measure an association. They cannot identify the aggressor side of trades or distinguish shallow liquidity from buying pressure.

The decision waits until Tuesday 00:00 UTC. Size a new purchase at 2,000 USDT divided by that close, rounded down to the quantity step. The actual debit includes fees and the simulated fill adjustment. Hold an existing long without topping up. Otherwise sell the whole position. The final timestamp overrides pending entries and closes any holding. There is no leverage, short sale, intraday stop or protection against a large gap. A missing interval clears history and requests liquidation on the next available bar.

## Two executions of the same decisions

The daily run covers December 2023 through November 2026. The first decision is on 1 January 2024. Timestamps label the end of a bar. The hourly diagnostic was added after seeing the daily result. It sums 24 hourly volumes per UTC day and uses the last hourly close for the signal. The audit checks every reconstructed daily OHLCV against the separate daily download, then checks the timestamps, sides and sizes across both executions.

| BTC spot, 10,000 USDT start | Fills | Final USDT | Max drawdown |
| --- | ---: | ---: | ---: |
| Daily, turnover filter | 36 | 9,912.45 | 11.84% |
| Hourly, turnover filter | 36 | 10,501.78 | 11.68% |
| Daily, trend alone | 42 | 10,124.53 | 10.95% |
| Hourly, trend alone | 42 | 10,806.28 | 11.78% |
| Daily, buy once and hold | 2 | 10,654.38 | 21.91% |
| Hourly, buy once and hold | 2 | 10,685.08 | 23.19% |
| Daily, 30 bp fee | 36 | 9,767.02 | 12.77% |
| Hourly, 30 bp fee | 36 | 10,356.46 | 11.85% |

Drawdowns use the engine equity curve at each feed's own frequency. Hold buys the same initial ticket on the first scheduled execution day. Exposure and time invested differ across rules.

[OrderMatchingEngine.Take](../../../src/Bytex.Backtest/OrderMatchingEngine.cs) prices a market buy at the midpoint between the close and high of the closing bar, rounded to the tick. A sale uses the low. This still applies with probabilistic slippage set to zero. On 16 January 2024 the same 0.04704 BTC order filled at 42,955.76 on the daily range and 42,575.54 on the last hour's range. Across all 18 round trips the hourly run saved 324.33501520 on entries, 264.93303900 on exits and 0.05940197 in fees. Neither bar range measures the actual historical spread.

The hourly profit is fragile. Removing its best round trip leaves a loss of 532.50 USDT. The audit also rotates the turnover observations inside each 28-day window while keeping prices fixed. Of the 27 nonzero rotations, 24 finish ahead of the original on daily bars and 26 on hourly bars. The rotations share data, so the results are descriptive.

## Other controls

| Daily simulation | Filter, final USDT | Trend alone, final USDT |
| --- | ---: | ---: |
| BTC, February 2020 through December 2023 | 18,922.89 | 19,465.08 |
| ETH, January 2024 through November 2026 | 11,019.03 | 12,287.04 |
| LTC, same period | 7,462.73 | 8,003.01 |
| XRP, same period | 13,665.00 | 12,753.40 |

Each market is a separate cash account. The early window and transfer assets are historical checks on familiar markets. They are not blind tests. With BTC daily bars the opposite filter ended at 9,906.03 USDT, a one-day circular shift of turnover at 9,885.64 and a two-day execution lag at 9,976.98. The independent model also prints all seven signal weekdays. The Monday rule stays fixed throughout the engine comparisons.

## Reproduction

Use the repository root on Linux with .NET 10 and Python 3.11+ (standard library only). Tested on Engine 1.0.1 at `0cc833d`. No exchange account is needed. The two download scripts fetch public Binance spot klines from `data-api.binance.vision/api/v3/klines`. Daily inputs run from 1 January 2020 through 30 November 2026 inclusive. BTC hourly inputs start 30 November 2023. The scripts reject missing intervals and revisions against [daily hashes](sha256.txt) and the [hourly hash](hourly.sha256).

```sh
ex=examples/community/astrorehan-turnover-clock
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/Impact.csproj" -c Release -m:1
dotnet run --file "$ex/Checks.cs" -c Release
python3 "$ex/fetch.py"
python3 "$ex/hourly.py"
for fee in 10 30
do
  dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj" "$ex/obj/market$fee" "$fee"
done
python3 "$ex/run.py"
python3 "$ex/audit.py"
```

Use fresh catalog paths. The builder refuses to overwrite existing archives. Its fixed instrument steps and 5 USDT minimum are simulation assumptions. The venue uses OHLC path execution, a 1% bar volume cap, seed 42 and 10 bp per fill unless marked 30 bp. No historical fee schedule or queue position is assumed.

To run just the saved configuration after building the catalog, run the following command.

```sh
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/manual"
```

The full runner writes 20 reports under `obj/<case>/turnover-btc/`. The audit independently rebuilds the order schedule, quantities, prices, commissions and cash using Python decimal arithmetic. It checks drawdowns against the saved equity curves and compares two base runs to the submitted result, ignoring only the three wall-clock fields. Six offline engine checks cover holding, changing only volume, a flat market, two missing-bar cases and a price change after the signal.
