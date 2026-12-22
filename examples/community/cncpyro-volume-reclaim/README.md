# Volume Reclaim

Does a failed break of a three-day low mean more if the market subsequently trades the entire breakdown candle's volume **above** the old low? This C# experiment compares that rule with acting on the first surviving candle. It uses six-hour BTC-USD bars and simulated USD cash.

## Reproduce the main result

Start at the repository root on this branch. Tested with .NET SDK 10.0.405 on Windows x64 and Bytex `9a6856b11a0cf7aad80eb03e0866953200437563`. No keys or live orders. The first build restores the existing Bytex dependencies.

```sh
dotnet run --project examples/community/cncpyro-volume-reclaim -- check
dotnet run --project examples/community/cncpyro-volume-reclaim -- prepare
dotnet run --project src/Bytex.Cli -- --plugins bin/reclaim/plugin backtest --config examples/community/cncpyro-volume-reclaim/backtest.json --output bin/review
dotnet run --project examples/community/cncpyro-volume-reclaim -- verify bin/review/volume-reclaim/result.json
```

- `check` runs 20 offline checks. `prepare` builds the catalog and stages only the strategy assembly in the plugin directory.
- [Coinbase Exchange public candles](https://docs.cdp.coinbase.com/api-reference/exchange-api/rest-api/products/get-product-candles), BTC-USD, 21,600 seconds per bar, requested in batches of up to 250 intervals. UTC opens from 2025-01-01 through 2025-12-31 inclusive. The strategy receives each finished bar at its **end**.
- [Program.cs](Program.cs) rejects gaps, duplicates and changed data. It hashes 1,460 ordered UTF-8 rows of `openUnixSeconds,low,high,open,close,volume` with invariant G29 decimals and LF endings. SHA-256 `3E6DE3C2FDAF178F8228CF0A59F0EA6419309B4F064B57B431348C64E3937C09`. Downloaded pages stay local under `bin/reclaim`.
- `verify` compares the replay with the unedited [result.json](result.json), ignoring only three wall-clock fields. It then recomputes the cash and trade totals from fills.

## Decision rules

1. Freeze the lowest low of the previous 12 bars when a candle trades below it but closes above it, with volume at least the prior 12-bar median. Call the new low **L**.
2. Allow four subsequent bars. Cancel on a close at or below the frozen floor or a low at or below L. Any other touch of the floor resets accumulated volume to zero. Count only consecutive bars strictly above the floor. Confirm when their volume reaches the entire break candle's volume. This is a conservative proxy for acceptance, with no inference about buyer identity.
3. At confirmation close **P**, size in BTC by rounding `min(300/P, 15/((P-L) + 0.001*(P+L)))` down to eight decimal places. Skip below 0.00001 BTC. One long at a time. No leverage. The USD 300 cap and USD 15 loss estimate apply at decision time. Neither bounds actual fills or losses.
4. Send a market buy one bar later. Queue a sale on a close at or below L, at or above `P + 2*(P-L)`, or after 11 held bars. Route it on the following bar. Skip four bars when flat again. The known sample end forces an exit and suppresses late entries.

**Execution.** SIM cash starts at USD 10,000. Both fees are modeled at 0.10% per fill. The bar volume limit is 0.1%, seed 27, with random slippage disabled. Even in `closeOnly` mode the [matching engine](../../../src/Bytex.Backtest/OrderMatchingEngine.cs) prices these market buys halfway from the close to the high and sells halfway to the low. Delayed exits and gaps matter.

## Results and controls

All monetary columns are USD. Net is Bytex trade P&L including fees. Drawdown is peak to trough.

| Run | Closed | Net | Fees | Worst trade | Max drawdown |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2025 submitted | 27 | +2.77 | 15.50 | -35.14 | 61.34 |
| 2025 no-turnover | 35 | -40.42 | 20.47 | -20.66 | 61.93 |
| 2025 first-cap | 27 | +30.60 | 34.30 | -85.77 | 125.10 |
| 2025 double-fees | 27 | -12.75 | 31.02 | -35.72 | 64.93 |
| Jan–Jun 2026 forward | 11 | -18.42 | 6.11 | -10.52 | 44.96 |

The main run finished flat with 54 fills, 15 wins and 12 losses. Gross USD 18.2806870918 less 15.50 in commissions gives **10,002.78** in ending cash. Rounding each trade separately accounts for the one-cent difference from the reported net.

I lowered the initial USD 1,200 cap after seeing the worst loss. That reduced drawdown and also gave up most of the gain. Waiting for turnover improved 2025 net versus the control but worsened its largest loss. Twice the fee erased the gain, and the later period lost money. These small samples show no dependable profit.

### Replay a control or try it offline

Reuse the CLI command above, replacing the value of `--config` with one of the paths below. Each writes to `bin/review/<run-id>/`. The full-result verifier is for the main run only.

- `bin/reclaim/no-turnover.json` takes the first subsequent bar that survives cancellation. `bin/reclaim/first-cap.json` restores USD 1,200. `bin/reclaim/double-fees.json` charges 0.20% per fill with unchanged sizing. All three are created by `prepare`.
- Run `dotnet run --project examples/community/cncpyro-volume-reclaim -- forward` for `bin/reclaim/forward.json`. Same rules, fresh cash, 724 bars from 2026-01-01 until 2026-07-01 exclusive. SHA-256 `40EB2469285B922CDA9D98E290D8269EFE6F04984352051D6C6D5FBA660BE0A0`.
- **No exchange access?** Run `dotnet run --project examples/community/cncpyro-volume-reclaim -- fixture` in place of `prepare`, then use `bin/reclaim/fixture.json`. On this 20-bar example a floor touch discards five units, then seven plus five confirm on the last eligible bar. Look for 1.82926829 BTC bought at 105.50 and sold at 117.00 in `fills.csv`. This tests execution only.
