# BTC perpetual depth continuation

A compiled Apache-2.0 strategy for the Binance linear BTCUSDT perpetual. It tests whether directional pressure survives paying to cross the spread twice. The simulator fills orders against archived bids and asks. The example uses no candles, generated ticks, or exchange credentials.

## Measured outcome

All four sessions earned a small gross profit after walking the ladder. Fees exceeded it on every date. The [CLI report](result.json) contains 139,519 inputs, 137,282 equity samples and zero faulted strategies.

| Date | Round trips | Fills | Gross USDT | Fees USDT | Net USDT |
| --- | ---: | ---: | ---: | ---: | ---: |
| Jan 1 | 13 | 32 | +10.6794 | 122.01018030 | −111.33078030 |
| Feb 1 | 13 | 47 | +11.5866 | 133.22686860 | −121.64026860 |
| Mar 1 | 15 | 55 | +15.4524 | 126.60731370 | −111.15491370 |
| Apr 1 | 15 | 55 | +2.0394 | 124.01501350 | −121.97561350 |
| **Total** | **56** | **189** | **+39.7578** | **505.85937610** | **−466.10157610** |

* Ending equity was **99,533.89842390 USDT**, a return of **−0.4661015761%**. Maximum drawdown was **466.10157610 USDT (0.4661015761%)**. Every position had more than one distinct marked equity value while open.
* Of 36 longs and 20 shorts, 33 trades won before fees and only one won after fees (1.79%). Average holding time was 30.46 seconds. All 56 positions closed within the session. The latest exit was at 02:53:45 UTC.
* All 112 orders filled. Thirteen traded at multiple prices, with a maximum of 16 levels on order `O-20250401-025208-009-009-112`. Charging every fill at its order's first price would overstate gross P&L by 1.5522 USDT. The report lists both `bookDepth` and `partialFills` under `applied`.
* Bytex reports Sharpe **−299.316703** and Sortino **−15.857790**. The engine annualizes four observed date returns by √252. Four very similar losses make their sample standard deviation tiny. These ratios have little predictive value for continuous trading.

### What the fees change

Summing sell proceeds less buy costs from the fills gives 39.7578 USDT across 1,011,718.7522 USDT of two-sided turnover. The break-even rate is **0.393 bp per side** (`10,000 × gross / turnover`). The assumed 5 bp costs about 9.03 USDT per round trip against a gross gain of 0.71 USDT. Even charging 2 bp on those same executions would leave a loss of 162.58595 USDT. This arithmetic says nothing about whether passive orders would fill. The experiment found no profitable after-fee signal.

### How the parameters were selected

All four dates were used for development. A reversal rule with a 15 bp excursion produced four trades. At 5 bp, a 15-minute reversal test lost 1,969.21 USDT over 29 trades and a continuation test lost 2,491.33 USDT over 38 trades, both at 0.5 BTC. The latter showed a positive average mark after 30 seconds, motivating the shorter horizon. A 30-second run with a 10 bp excursion exhausted the ladder on three entries. The final version uses the earlier 5 bp threshold, smaller size, a depth check and a ten-minute cooldown. These comparisons are exploratory and in-sample. A test of generalization would require new sessions with parameters fixed in advance.

## Reproduce

Use the .NET 10 SDK at engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. Run these PowerShell commands from the repository root. Choose a dedicated directory outside any Git checkout. A single build of the verifier also builds the plugin and the Bytex CLI.

```powershell
$entry = "examples/community/slx202-orderbook-imbalance-microstructure"
$work = Join-Path ([IO.Path]::GetTempPath()) "bytex-depth-continuation"
$build = Join-Path $work "build"
$config = (Resolve-Path "$entry/backtest.json").Path
dotnet build "$entry/verify/Verify.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false --artifacts-path "$build"
dotnet "$build/bin/Verify/release/Verify.dll" "$work"
```

The verifier downloads about 386 MB of compressed data to `$work/tardis`, checks all eight SHA-256 digests pinned in [Program.cs](verify/Program.cs) and creates `$work/catalog`. Subsequent runs reuse that catalog. Use a fresh work directory to repeat acquisition. The first CLI report is `$work/reports/slx202-depth-continuation/result.json`.

To run the compiled plugin separately after preparation, keep the same shell variables and run the following commands. The working directory resolves both `./catalog` paths in [backtest.json](backtest.json).

```powershell
Push-Location $work
try {
    dotnet "$build/bin/Bytex.Cli/release/bytex.dll" --plugins "$build/bin/Slx202OrderbookImbalance/release" backtest --config "$config" --output ./manual
} finally {
    Pop-Location
}
```

## Data and time

[Tardis Binance USDS-M Futures](https://docs.tardis.dev/historical-data-details/binance-futures) makes first-of-month CSVs available without a key. The verifier uses `TardisDataClient` with `ApiKey = null`, disables its environment fallback for this process and maps `bx-market:v2/BINANCE/BTCUSDT-PERP` to `binance-futures`, symbol `BTCUSDT`. The two daily files are `book_snapshot_25` and `trades`. The event-time window on each date is 00:00:00 inclusive to 03:00:00 UTC exclusive.

| UTC date | Source books | Books replayed | Source trades | Trades replayed |
| --- | ---: | ---: | ---: | ---: |
| 2025-01-01 | 161,228 | 10,798 | 249,413 | 22,278 |
| 2025-02-01 | 170,093 | 10,796 | 226,691 | 18,238 |
| 2025-03-01 | 196,062 | 10,797 | 502,105 | 34,538 |
| 2025-04-01 | 190,680 | 10,798 | 267,100 | 21,276 |
| Total | 718,063 | 43,189 | 1,245,309 | 96,330 |

The sample contains the first snapshot and first trade in each occupied receipt-time second, plus every trade of at least 0.25 BTC. A qualifying first trade appears once. This bounds the size of the equity curve but misses subsecond moves and can understate drawdown. The signed flow signal deliberately measures only larger trades.

`LoadBookSnapshotsAsync` caches a whole daily gzip even with a one-row limit. After checksum verification, the loader copies selected CSV lines unchanged to `$work/sampled` and calls the same adapter to decode their ladders. This avoids allocating 50 levels for each discarded row. `LoadTradesAsync` reads the trades directly. The verifier writes both streams to Parquet with the original exchange and receipt timestamps. The book sequence is an adapter-generated row number.

## Decision and execution

1. Bytex merges `book_depth` and `trades` by receipt time in 50,000-event chunks. Each `OrderBookDepth` replaces the L2 book atomically. The matching engine sees it first. A registered `BookImbalance` then reads ten levels per side before `OnOrderBook`. The subscription's 30-day timer and an update-count guard prevent unchanged books from advancing the signal.
2. With bid and ask quantities B and A, smooth `(B − A) / (B + A)` with EWMA weight 0.2. Trade ticks update the last price for the strategy and mark open risk in the engine. Add buyer-initiated large volume with a positive sign and seller-initiated volume with a negative sign. Multiply both signed and absolute accumulators by 0.9 on each fresh book.
3. Warm up for 300 complete books with a trade price. On each complete book, update a slow EWMA of the last trade price with weight 1/300, seeded by the first observed price. Require at least 1 BTC of decayed volume, a print within two seconds, and a positive spread of at most 0.5 bp of midpoint.
4. Buy when smoothed depth and signed volume share are both at least +0.35 and mid is at least 5 bp above the reference. Sell short on the symmetric negative signal. Require enough opposing size inside ten levels for 0.1 BTC. Submit one market entry, with no stacking or concurrent orders.
5. Compare the executable bid for longs or ask for shorts to the volume-weighted entry. Send a reduce-only market exit after 30 seconds, at a 10 bp loss or at a 20 bp gain, whichever is observed first on a fresh book. Retry any unfilled exit balance on subsequent books. Wait 600 seconds after closing. Block entries from 02:59:00 and flatten from 02:59:30 UTC. Signals reset on the first event of a new UTC day. The verifier rejects exposure across any session gap.

The account starts with 100,000 USDT, netting and 1× leverage. The instrument uses a 0.1 USDT price tick, 0.001 BTC size step and modelled initial and maintenance margins of 100% and 0.5%. The stored fee assumptions follow [Binance's illustrative USDⓈ-M calculation](https://www.binance.com/en-PH/support/faq/detail/360033544231), 2 bp maker and 5 bp taker on each fill. All orders take liquidity. No discount, funding stream or random slippage is applied. Seed 9, zero simulated latency and `availableSize` matching let a market order consume the displayed ladder at multiple prices. This omits queue changes during order transit and the market's response to our trades. Stops are sampled triggers, so losses can exceed the threshold.

## What the verifier checks

* Two independent CLI processes load the plugin. The verifier compares all serialized result fields except the three wall-clock fields `runStarted`, `runFinished` and `elapsedSeconds`. It checks the submitted [result.json](result.json) the same way.
* `bookDepth` must be present in `applied`. The verifier also requires one order filled at distinct prices. It checks an actual 25-level snapshot at 2025-01-01 00:00:01.007813 UTC. The ten bids sum to 1.015 BTC and the ten asks to 7.922 BTC, giving an imbalance of −0.7728544254.
* A separate streaming run replaces the strategy one second before its first entry, halfway through that position and one second into the cooldown. At each cut it saves, stops and removes the instance, registers a fresh instance, loads its checkpoint and replays the unchanged book. The saved bytes must be identical. The complete report must match the CLI through the final session.
* This tests strategy restarts with the same engine cache, exchange, open positions and clock. Bytex seeds order IDs from cached orders. The checkpoint carries the settings, session date, last trade and time, book counter, smoothed signals, warm-up count, pending exit and cooldown. The next snapshot fully recomputes the raw indicator. A cold recovery of the entire exchange process is outside this test.

## Authorship and license

Original community example, Apache-2.0. OpenAI Codex assisted with the design, C# implementation, verification and documentation. The market data stays outside the repository.
