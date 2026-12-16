# ETH/BTC statistical arbitrage on Binance USD-M perpetuals

**4h closes · 8h funding · January 2024 through December 2025 · USDT**

[EthBtcPairs](EthBtcPairs.cs) trades both contracts at once. A low ETH/BTC ratio buys ETH and sells BTC. A high ratio reverses both legs. Each trade starts close to dollar neutral. If ETH and BTC then rise by the same percentage, the two price gains and losses approximately cancel. Their relative return, four execution costs and the difference in funding determine the outcome.

Original C# plugin `slx202.eth-btc-statarb-pairs` under [Apache-2.0](../../../LICENSE). The [configuration](backtest.json) and [unmodified report](result.json) use Bytex 0.11.0 at [a0e400c3438e29dd0839bca6b081491c097606b2](https://github.com/BYTEX-TRADE/bytex/commit/a0e400c3438e29dd0839bca6b081491c097606b2), Windows and .NET SDK 10.0.405.

## Results

**37 round trips made 1,390.36489651 USDT after fees and funding.** The account started with 100,000 USDT and ended flat with 101,390.36489651 USDT. Both directions lost money in 2024. Gains in 2025 accounted for the entire positive two-year result.

| Account reconciliation | USDT |
| --- | ---: |
| Price P&L from fills, including adverse ticks | +2,131.39783000 |
| Taker commissions | −744.33509617 |
| Position P&L in `currencies[0].realizedPnl` | +1,387.06273383 |
| ETH funding | +13.83452040 |
| BTC funding | −10.53235772 |
| Net funding across 546 payments | +3.30216268 |
| Ending balance less starting balance | **+1,390.36489651** |

At this revision [Results.cs](../../../src/Bytex.Backtest/Results.cs) sums position P&L for `totalPnl`, `returnPercent` and the position statistics. The venue credits funding to cash separately. The reported return is **1.38706273383%**. Cash gained **1.39036489651%**. The 6,579 samples in `equityCurves.USDT` exclude funding. Their maximum drawdown was 1,649.68820498 USDT (1.6349774%). Adding cumulative funding at each timestamp gives **1,658.79157923 USDT (1.6439434%)**. Both measures can miss intrabar losses. The engine's daily Sharpe and Sortino were 0.32994 and 0.47094 before funding.

### Pair attribution

Join the two flat positions by identical opening and closing timestamps. Sum their realized P&L, which already includes commissions, then add the signed funding payments while held. Group by ETH entry side and UTC close year. No pair spanned New Year. P&L and funding below are in USDT. A win means the combined trade made money after all modeled costs.

| Period | ETH / BTC | Wins / pairs | Fees | Signed funding | Net P&L |
| --- | --- | ---: | ---: | ---: | ---: |
| 2024 | Long / short | 6 / 12 | 241.36230393 | −7.70579845 | −97.04570238 |
| 2024 | Short / long | 1 / 5 | 100.14298302 | +1.71068014 | −408.22390288 |
| **2024** | Both | **7 / 17** | 341.50528695 | −5.99511831 | **−505.26960526** |
| 2025 | Long / short | 8 / 11 | 223.13114559 | +5.46429793 | +1,278.00775234 |
| 2025 | Short / long | 6 / 9 | 179.69866363 | +3.83298306 | +617.62674943 |
| **2025** | Both | **14 / 20** | 402.82980922 | +9.29728099 | **+1,895.63450177** |
| Both years | Long / short | 14 / 23 | 464.49344952 | −2.24150052 | +1,180.96204996 |
| Both years | Short / long | 7 / 14 | 279.84164665 | +5.54366320 | +209.40284655 |
| **Total** | Both | **21 / 37** | 744.33509617 | +3.30216268 | **+1,390.36489651** |

The best pair earned 635.03694241 USDT and the worst lost 536.58772817 USDT. Pair win rate was 56.76%. Bytex counts each leg separately in `trades`, with 36 winners and 38 losers across 74 positions. All 148 orders filled fully as takers. There were zero volume-limited fills, liquidations, strategy faults or remaining positions. Of 37 exits, 23 reached the time limit, 13 reverted and one hit the spread stop. Most trades used the full holding period.

## Signal and risk rules

1. **Join completed bars.** Subscribe to the two BINANCE provider series in [backtest.json](backtest.json). Accept one positive, unrevised close per instrument and exact `EventTime`. Either leg can arrive first. A newer timestamp replaces an unmatched observation. Ignore stale and duplicate observations. A gap between pairs clears the window and requests an exit at the next complete observation. No price is carried forward.
2. **Measure the spread.** Use the last 84 consecutive pairs (14 days), including the current pair. With `s = ln(ETH close / BTC close)`, compute `Z = (s − mean) / population standard deviation`. [Spread.cs](Spread.cs) reduces the ratio by powers of two, evaluates the odd-power log series and uses Newton iteration for the square root. All strategy calculations use decimal arithmetic. A constant window cannot open a trade.
3. **Screen for regime changes.** For the 83 changes in log ratio, require the RMS change over the last six bars to be at most 1.5 times the full-window RMS. Require absolute first-to-last displacement divided by the sum of absolute changes to be at most 0.25. This limits exposure to volatility shocks and persistent one-way moves. Require the newest change to point back toward the mean while the ratio is still extreme. These are heuristics, with no assumption of proven cointegration.
4. **Enter one pair.** While flat and eligible, `−3.5 < Z ≤ −2` opens long ETH and short BTC. `2 ≤ Z < 3.5` opens short ETH and long BTC. Target 10% of free USDT per leg, 20% gross. Floor BTC to its 0.001 lot first and floor ETH to match that BTC notional. Apply both contracts' quantity and notional limits and skip a mismatch over 0.1% of BTC notional. The largest absolute entry difference after slippage was 3.61601 USDT. Quantities stay fixed during a trade. Dollar exposure drifts with prices and the pair retains beta and basis risk.
5. **Exit together.** Close both legs when `|Z| ≤ 0.5`, when a jump crosses the entire mean band, at `|Z| ≥ 3.5`, or after 18 four-hour intervals (72 hours). Check exits even when the entry filter fails. After a stop or timeout, require another visit to the mean band before re-entry. The final scheduled close is a flatten-only observation. No same-close reversal.
6. **Protect the account.** On every complete pair, mark dedicated account equity as USDT balance including funding plus both unrealized P&Ls at the synchronized closes. An 8% loss from peak latches a halt and requests both exits. The halt survives restart. Gaps, execution costs and failed orders can push losses past the threshold.

### Execution and restart

The netting margin venue starts with 100,000 USDT, 3× leverage, liquidation enabled, `ohlcPath`, 10% bar participation, seed 42, zero latency and one adverse tick on every fill. ETH and BTC ticks were 0.01 and 0.1 USDT, lots 0.001 each and minimum notionals 20 and 50 USDT respectively. Catalog maker/taker rates were 0.02% / 0.05%. The illustrative `TieredMarginModel` sets initial / maintenance floors of 5% / 2.5% from zero, 10% / 5% from 25,000 and 20% / 10% from 100,000 USDT per leg. Initial margin also respects the leverage floor of one third. These settings use a single instrument snapshot and illustrative brackets throughout.

**Atomicity is at the decision level.** [SimulatedExchange.SubmitList](../../../src/Bytex.Backtest/SimulatedExchange.cs) routes a list through the first instrument's matching engine. This strategy instead sends ETH then BTC through their own engines in the same callback. Each entry uses fill-or-kill. A failed first order suppresses the second when known synchronously. An incomplete pair triggers an immediate attempt to flatten after synchronous execution. Exits use reduce-only immediate-or-cancel orders tied to position IDs. The strategy checks for outstanding orders, mismatched holdings and residual exits on subsequent paired closes. Separate contracts have no all-or-none fill guarantee. All observed entries and exits had identical timestamps across legs. Same-close fills are optimistic, especially immediately before funding. This example targets the configured simulator.

`OnSave` records the settings and a versioned, bounded snapshot of the rolling window, unmatched leg, last timestamp, intended signed quantities, entry time, exit intent, re-entry block, equity peak and halt. `OnLoad` checks the version, settings and state before restoration. The engine must also retain the account, positions and order cache, which seeds client order IDs. Normal CLI runs start fresh. The replay helper replaces the strategy eight times, including between legs during a trade. It compares checkpoint bytes, final state and all report fields except wall-clock measurements. It also reverses both bar feeds, then all four feeds. With funding reversed it compares each signed payment by timestamp and instrument and the final account at each timestamp because intermediate cash postings change order. Separate stress cases restrict BTC liquidity on the first entry and lower the drawdown guard to 0.01% to exercise failure recovery and the persistent trading halt.

### Parameter sensitivity

This is an in-sample example. An earlier two-week version with 20% per leg and no turn confirmation lost 7,505.15235208 USDT over 33 pairs and halted in April 2025. Seeing that drawdown motivated smaller legs and confirmation. The revised version kept the two-week window. Changing only `lookback` in copies of the configuration produced the following continuous two-year runs.

| Window | Pairs | Net including funding (USDT) | Drawdown including funding |
| --- | ---: | ---: | ---: |
| 42 bars / one week | 29 | −298.45090690 | 1.6542% |
| 84 bars / two weeks | 37 | +1,390.36489651 | 1.6439% |
| 126 bars / three weeks | 26 | +1,148.13068583 | 1.0793% |

The sign changes with the window and calendar year. The history offers limited evidence for a persistent edge. Neither year is an untouched validation period.

## Reproduce from the repository root

Use the pinned checkout with this directory present, .NET 10, PowerShell 7 and Python 3 on PATH. The Python tools use only the standard library. Run all blocks in one shell. Public Binance access is required. No API key or subscription was used.

### 1. Build and isolate the plugin

Only the strategy DLL goes in the plugin directory. Bytex supplies the shared assemblies. The separate [replay project](reproduce/Replay.csproj) imports funding and exercises the plugin against the engine.

```powershell
$ErrorActionPreference = "Stop"
$name = "slx202-eth-btc-statarb-pairs"
$dir = (Resolve-Path "examples/community/$name").Path
$work = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path "$work/plugins" | Out-Null
$work

dotnet build src/Bytex.Cli -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "CLI build failed" }
dotnet build "$dir/Slx202EthBtcPairs.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "Strategy build failed" }
dotnet build "$dir/reproduce/Replay.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "Replay build failed" }
$cli = (Resolve-Path "src/Bytex.Cli/bin/Release/net10.0/bytex.dll").Path
$replay = "$dir/reproduce/bin/Release/net10.0/Replay.dll"
Copy-Item "$dir/bin/Release/net10.0/Slx202EthBtcPairs.dll" "$work/plugins/"
```

### 2. Fetch, validate and populate a new catalog

[fetch.py](reproduce/fetch.py) calls [Binance USD-M market data](https://developers.binance.com/en/docs/catalog/core-trading-derivatives-trading-usd-s-m-futures/api/rest-api/market-data) at `https://fapi.binance.com/fapi/v1/klines` and `https://fapi.binance.com/fapi/v1/fundingRate` for ETHUSDT and BTCUSDT. The UTC window includes January 1, 2024 and excludes January 1, 2026. Each symbol has 4,386 klines and 2,193 rates. The run consumed all 13,158 inputs.

The script checks the grid and the hashes below. It preserves OHLCV and rate strings in ASCII CSV with a header and LF line endings. Candle timestamps use the exchange's inclusive close in milliseconds, field 6 counting from zero. The first is 2024-01-01 03:59:59.999 UTC and the last is 2025-12-31 23:59:59.999 UTC. The two feeds retain the actual `fundingTime` values, including offsets of up to 16 ms from the scheduled boundary.

[Program.cs](reproduce/Program.cs) maps each historical settlement to a `FundingRateUpdate` with matching event and creation times and no forecast of the next settlement. It uses `MarketArchive.WriteFundingRatesAsync` and verifies every row on readback. Both `funding` streams are explicit in the config. A rate charges only an open position. Bytex values it at the latest trade close in this replay, so the signed cash flow is `−signed quantity × last close × funding rate`, rounded to eight USDT decimals. The API's mark price is unused. At an eight-hour boundary a fill on the just-completed bar precedes settlement, so a new pair can be charged immediately and a just-closed pair avoids that payment.

```powershell
Push-Location $work
try {
    python "$dir/reproduce/fetch.py"
    if ($LASTEXITCODE) { throw "Input verification failed" }
    dotnet $cli catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type UsdMFutures --quote USDT
    if ($LASTEXITCODE) { throw "Instrument fetch failed" }
    foreach ($s in "ETHUSDT", "BTCUSDT") {
        $series = "bx-candle:v2/BINANCE/$s-PERP/hour/4/last/provider"
        dotnet $cli catalog import-csv --path ./catalog --file "./$s-4h.csv" --kind bars --timestamp-format unix_ms --instrument "bx-market:v2/BINANCE/$s-PERP" --candle-series $series
        if ($LASTEXITCODE) { throw "Bar import failed for $s" }
    }
    dotnet $replay funding
    if ($LASTEXITCODE) { throw "Funding import failed" }
    Get-ChildItem ./catalog -Recurse -Filter *.parquet | ForEach-Object {
        $_.Directory.Parent.Name
        (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
} finally {
    Pop-Location
}
```

Each archive stream contains one Parquet segment. The segment name varies. Two fresh imports produced the same file contents at the pinned revision.

| Input | CSV SHA-256 | Parquet SHA-256 |
| --- | --- | --- |
| ETHUSDT-4h | `eee70e16ec4ed6678b7a33271dbbd62cb2afb13cdb380c061b3f6da5bcb0a25c` | `f4e86e4dd9546abfc6007cb8577c3d95c906869a5f5cc7e0c38f0ed450c3107b` |
| BTCUSDT-4h | `60d6ca9f12ed20f153c96ce7a01c33500d57858fe7509b133b6c23615bf4b7a4` | `d6e2e6e90efe7588c46fc95ae12a721693b10db01cbdc5f4e082a6b638e59d5e` |
| ETHUSDT-8h | `7b8cb3618f23714c9062cf6cd924798b3bad93861f7676d26cd996c83dea2b17` | `acde863acdf7ffcecfd0e35af131939440e9be4591f15c58f0b1e4ed32f0448e` |
| BTCUSDT-8h | `eb3bdafe36399e7495d7a7ebed66cb221b4f100f516fa17fa14ad8d679b7fb95` | `75eba254e58e7d9e469f89921c9956a0a29ac076af1c990d485527f8bf0a6a6e` |

### 3. Run the CLI twice, reconcile the report and test restarts

```powershell
Push-Location $work
try {
    foreach ($out in "one", "two") {
        dotnet $cli --plugins ./plugins backtest --config "$dir/backtest.json" --output "./$out" > "$out.log"
        if ($LASTEXITCODE) { throw "Check $work/$out.log" }
    }
    python "$dir/reproduce/audit.py" "one/$name/result.json" "two/$name/result.json" "$dir/result.json"
    if ($LASTEXITCODE) { throw "Report audit failed" }
    dotnet $replay verify "$dir/backtest.json"
    if ($LASTEXITCODE) { throw "Replay verification failed" }
} finally {
    Pop-Location
}
```

[The audit](reproduce/audit.py) first compares both files as raw bytes. **The raw files differ in exactly three lines.** [BacktestEngine.Run](../../../src/Bytex.Backtest/BacktestEngine.cs) reads UTC wall time and a stopwatch. [ReportWriter](../../../src/Bytex.Backtest/Results.cs) writes `runStarted`, `runFinished` and `elapsedSeconds` on every run. The comparison removes only those lines and requires exact byte equality without reserializing JSON. Comparison with the checked-in file additionally allows Git's line-ending conversion. The audit rechecks fill prices, fees, paired timestamps, funding amounts, cash and drawdown against the four source CSVs.

| Report bytes | SHA-256 |
| --- | --- |
| First raw CLI output, submitted unchanged with CRLF | `4d87c78265ed73c3578761b42af58911fc3cf46e77578379663a395379e7a4c2` |
| Second raw CLI output with CRLF | `73c40d8bb8467c9d712f77e8a39eb9211edcb339d32fb95cce7a4b51f85ba6ee` |
| Either output without the three timing lines, CRLF | `bb0605b99031a8b234e212205b9fe812fa920b0b514f9c32c3e42ea58888d99d` |
| Same comparison with LF | `acb829fa29d3de2a58906363575580432efd625938d920cc19ffb3d0c1f55cf5` |

The two raw reports are in `$work/one/$name/result.json` and `$work/two/$name/result.json`. The temporary directory also holds the catalog, input CSVs, plugin copy and logs. Keep generated files out of the contribution.

### 4. Run the repository artifact checks

```powershell
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false --filter "FullyQualifiedName~ShippedArtifactsTests"
```

The separate [ShippedExampleTests](../../../tests/Bytex.Cli.Tests/ShippedExampleTests.cs) at this revision tries to deserialize the required community report as a strategy document. It rejects `runId` in the engine output. [PR #5](https://github.com/BYTEX-TRADE/bytex/pull/5) addresses that classification.
