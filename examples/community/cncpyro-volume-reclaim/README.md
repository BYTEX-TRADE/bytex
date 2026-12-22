# Volume Reclaim

**What does chasing a rebound cost?** A failed break of a three-day low is only a candidate. Wait for a full candle's worth of volume to clear the old floor, then either buy within the price agreed one bar earlier or let the order expire.

In seven separate BTC-USD replays, the revised entry had smaller drawdowns than the market entry in every period. **Five of seven still lost money.** This is a simulated execution experiment. The full comparison is below.

## Reproduce the main result

Start at the repository root on this branch. Tested with .NET SDK 10.0.405 on Windows x64 and Bytex `9a6856b11a0cf7aad80eb03e0866953200437563`. No keys or live orders. The first build restores the existing Bytex dependencies.

```sh
dotnet run --project examples/community/cncpyro-volume-reclaim -- check
dotnet run --project examples/community/cncpyro-volume-reclaim -- prepare
dotnet run --project src/Bytex.Cli -- --plugins bin/reclaim/plugin backtest --config examples/community/cncpyro-volume-reclaim/backtest.json --output bin/review
dotnet run --project examples/community/cncpyro-volume-reclaim -- verify bin/review/volume-reclaim/result.json
```

- `check` runs 23 offline checks. `prepare` builds the catalog and stages only the strategy assembly in the plugin directory.
- [Coinbase Exchange public candles](https://docs.cdp.coinbase.com/api-reference/exchange-api/rest-api/products/get-product-candles), BTC-USD, 21,600 seconds per bar, requested in batches of up to 250 intervals. UTC opens from 2025-01-01 through 2025-12-31 inclusive. The strategy receives each finished bar at its **end**.
- [Program.cs](Program.cs) rejects gaps, duplicates and changed data. It hashes 1,460 ordered UTF-8 rows of `openUnixSeconds,low,high,open,close,volume` with invariant G29 decimals and LF endings. SHA-256 `3E6DE3C2FDAF178F8228CF0A59F0EA6419309B4F064B57B431348C64E3937C09`. Downloaded pages stay local under `bin/reclaim`.
- `verify` compares the replay with the unedited [result.json](result.json), ignoring only three wall-clock fields. It then checks buy limits, cancellations and notional caps, then recomputes cash and trade totals from fills.

## Decision rules

1. Freeze the lowest low of the previous 12 bars when a candle trades below it but closes above it, with volume at least the prior 12-bar median. Call the new low **L**.
2. Allow four subsequent bars. Cancel on a close at or below the frozen floor or a low at or below L. Any other touch of the floor resets accumulated volume to zero. Count only consecutive bars strictly above the floor. Confirm when their volume reaches the entire break candle's volume. This is a conservative proxy for acceptance, with no inference about buyer identity.
3. At confirmation close **P**, size in BTC by rounding `min(300/P, 15/((P-L) + 0.001*(P+L)))` down to eight decimal places. Skip below 0.00001 BTC. One long at a time. No leverage. The USD 300 cap and USD 15 loss estimate apply at decision time. Neither bounds actual fills or losses.
4. One bar later, discard a plan if that bar touched L or went lower. Otherwise send an immediate-or-cancel buy limited to P. The engine can fill at a better price, or cancel if the market has moved above P. No chase or resting order.
5. Queue a market sale on a close at or below L, at or above `P + 2*(P-L)`, or after 11 held bars. Route it on the following bar. Skip four bars when flat after a fill, cancellation or discarded plan. The known sample end forces a sale and suppresses late entries.

**Execution.** SIM cash starts at USD 10,000. Both fees are modeled at 0.10% per fill. Six-hour bars, 0.1% bar volume limit, seed 27, no random slippage. In `closeOnly` mode a crossing limit can take the closing quote. The [matching engine](../../../src/Bytex.Backtest/OrderMatchingEngine.cs) prices market buys halfway from close to high and market sells halfway from close to low. This asymmetry and fewer fills affect the comparison. There is no historical order book here.

## Inspect the submitted result

2025 finished flat at **USD 10,029.49**. Of 24 buys, 12 filled and 12 canceled. Seven winners and five losers. The 24 fills produced USD 36.2440803605 gross less 6.75 in fees. Net trade P&L was **+29.49**, maximum drawdown **21.62**, worst trade **−8.40**.

Three 2025 controls are built by `prepare`. Reuse the CLI command above with `--config bin/reclaim/<name>.json`. Figures in USD, including fees.

| Change | Name | Trades | Net | Max drawdown |
| --- | --- | ---: | ---: | ---: |
| First surviving bar without waiting for turnover | no-turnover | 14 | -47.86 | 69.45 |
| Restore initial 1,200 decision cap | first-cap | 12 | +87.50 | 48.66 |
| 0.20% per fill with unchanged sizing | double-fees | 12 | +22.77 | 22.21 |

**No exchange access?** Use `fixture` instead of `prepare`, then run the CLI with `--config bin/reclaim/fixture.json`. A touch discards five units, then seven plus five confirm on the last eligible bar. In `bin/review/fixture/fills.csv`, 1.82926829 BTC buys at 103.00 under the 104 limit and sells at 117.00. This 20-bar example checks execution only. The full verifier is for the submitted result.

## Seven windows, including the failures

I reduced the initial cap after a market-entry loss of USD 85.77. The first version then entered at market one bar after the decision, even if the low had broken. After seeing those results, I added invalidation and a price ceiling. The comparison changes both together. These are retrospective tests, with no untouched validation period. All periods use fresh cash and start flat. Dollar figures are USD. DD is maximum peak-to-trough drawdown.

| UTC window | Market trades | Market net | Market DD | Limit trades | Limit net | Limit DD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2021 | 24 | -69.39 | 119.72 | 13 | +12.67 | 60.74 |
| 2022 | 23 | -110.90 | 125.85 | 7 | -75.68 | 96.91 |
| 2023 | 26 | -61.18 | 113.55 | 14 | -42.20 | 67.47 |
| 2024 | 22 | -82.40 | 125.42 | 13 | -29.92 | 48.43 |
| 2025 | 27 | +2.77 | 61.34 | 12 | +29.49 | 21.62 |
| Jan–Jun 2026 | 11 | -18.42 | 44.96 | 6 | -2.30 | 16.78 |
| Jul–Nov 2026 | 11 | -74.05 | 77.78 | 6 | -14.91 | 21.20 |

Summed trade P&L fell short of breakeven by 413.57 for market entries and 122.85 for limited entries. These sums are across independent windows. The largest revised loss was 32.98 in 2022, more than twice the sizing estimate. A buy ceiling cannot protect a delayed market exit. Reduced exposure explains part of the improvement. This evidence does not establish profitability.

### Rebuild the table

The history command pins each window's UTC boundaries and full SHA-256 in [Program.cs](Program.cs). Calendar years use January through December, followed by the two 2026 intervals shown above. Each named configuration runs independently. From the repository root in a POSIX shell or Git Bash, after building the CLI as above, run

```sh
set -e
dotnet run --project examples/community/cncpyro-volume-reclaim -- history
for period in 2021 2022 2023 2024 2025 2026H1 2026JulNov; do
  for mode in market limit; do
    dotnet run --no-build --project src/Bytex.Cli -- --plugins bin/reclaim/plugin backtest --config "bin/reclaim/$period-$mode.json" --output bin/history
  done
done
```

Open each `bin/history/<period>-<mode>/result.json`. Read `trades.closedPositions`, then `totalPnl` and `maxDrawdown` in the USD currency row.
