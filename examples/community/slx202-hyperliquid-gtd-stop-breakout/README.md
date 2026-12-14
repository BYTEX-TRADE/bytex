# Hyperliquid BTC perpetual · GTD stop-limit breakout

A narrowing range creates a short-lived opportunity to trade against the side that has been paying funding. This [C# strategy](HyperliquidGtdStopBreakout.cs) rests one stop-limit order beyond the range, gives it three more four-hour bars to fill and protects each fill with a reduce-only trailing stop. [Apache-2.0](../../../LICENSE) · [Run configuration](backtest.json) · [Original engine report](result.json)

**Backtest only.** The [Bytex matching engine](../../../src/Bytex.Backtest/OrderMatchingEngine.cs) implements the trailing order and venue expiry. The [live adapter](../../../src/Bytex.Adapters.Hyperliquid/HyperliquidExecutionClient.cs) at this revision cannot route this trailing order. The plugin checks its environment before trading.

## Results in USDC

The account started with 100,000 USDC and finished flat with **104,330.64627073 USDC**. The run spans 2024-12-01 04:00 through 2026-12-14 12:00 UTC. The result depends heavily on intrabar execution assumptions.

| Measure | Result |
| --- | ---: |
| Trading P&L after commission | +4,083.43697830 |
| Commission included in trading P&L | 1,071.30054170 |
| Net funding across 1,409 payments | +247.20929243 |
| Change in balance including funding | +4.33064627% |
| Engine return excluding funding | +4.08343698% |
| Engine maximum drawdown | 4,867.36930937 (4.50019740%) |
| Maximum sampled drawdown including funding | 4.38835359% |
| Profit factor / largest losing trade | 1.3673 / −767.31929278 |
| Closed / winning / losing positions | 43 / 18 / 25 |
| Orders / fills | 101 / 86 |

[Results.cs](../../../src/Bytex.Backtest/Results.cs) derives `totalPnl` and `returnPercent` from positions. The [exchange](../../../src/Bytex.Backtest/SimulatedExchange.cs) posts funding to the account separately. The [audit](Replay/Audit.cs) reconciles starting cash plus trading P&L plus the signed `funding[].amount` to `endingBalance`. It adds cumulative funding to each `equityCurves.USDC` sample before recomputing peak-to-trough drawdown. Intrabar drawdowns can be larger.

| Side | Trades | Wins | Trading P&L | Funding |
| --- | ---: | ---: | ---: | ---: |
| Long | 9 | 4 | +106.37592532 | −5.13741524 |
| Short | 34 | 14 | +3,977.06105298 | +252.34670767 |

The short side accounts for almost all the gain. By UTC closing year, the two December 2024 trades lost 319.38 USDC, 25 trades in 2025 gained 7,845.85 and 18 trades in 2026 lost 3,443.03 before funding. The funding direction filter was added after observing an unfiltered prototype on these data. These are in-sample observations, with no independent performance validation.

## Signal, sizing and protection

1. **Wait for contraction.** At each completed BTC-PERP four-hour close, compare two adjacent, disjoint 12-bar Donchian channels. Include the new close's candle in the recent window. Its high must be lower and its low higher than the previous channel's edges. Its width must be at most 75% of the previous width. Ignore revisions and stale bars. A missing interval restarts that window's warm-up.
2. **Choose the side.** Sum the 24 consecutive hourly funding rates ending in the UTC hour immediately before this close. Require negative carry and a close in the upper quarter for a long, positive carry and a close in the lower quarter for a short. Skip zero carry, stale rates, an existing order or position, and the close of an exit. Past receipts do not imply positive funding during the trade.
3. **Arm once.** Set the buy trigger at the first whole dollar strictly above the recent high, or the sell trigger at the first whole dollar below the low. Freeze the arithmetic mean of the recent 12 true ranges as ATR. Place the limit `ceil(0.35 × ATR)` dollars beyond the trigger in the same direction. A move through the limit can leave a triggered order unfilled. Keep the original price and deadline. Only arm when the deadline precedes `sessionEnd`, set equal to the run end.
4. **Budget risk.** Let `F` be free USDC, `D = ceil(2 × ATR)`, `P = max(trigger, limit)` and `f` the higher instrument fee rate. Take the smaller of `0.005 × F / (D + f × (2 × P + D))` and `0.50 × F / P` BTC. Apply catalog caps, floor to 0.00001 BTC and enforce the catalog minimums and a 10 USDC strategy floor. All strategy price, rate, fee and size calculations use `decimal`. Gaps, latency and funding can exceed the 0.5% budget.
5. **Protect the fill.** Cancel any entry remainder. For each fill, submit `OrderFactory.TrailingStopMarket` with the opposite side, the filled quantity and `reduceOnly: true`. The explicit hard trigger starts `D` dollars below a long fill or above a short fill. The same order trails at a fixed `ceil(3 × ATR)` price offset. The engine only tightens this trigger. A position close cancels remaining working orders scoped to this market and strategy.

## Order audit

| Bytex order | Submitted | Filled | Expired |
| --- | ---: | ---: | ---: |
| `StopLimit` with `TimeInForce.Gtd` | 58 | 43 | 15 |
| `TrailingStopMarket` with `reduceOnly` | 43 | 43 | 0 |

- **GTD timing.** `ExpireTime = signal close + 16 hours`. The matcher tests expiry before matching at the deadline. Of the 43 fills, 32 came at +4 h, seven at +8 h and four at +12 h. All 15 unfilled orders emitted exactly one `OrderExpired` at +16 h with zero filled quantity.
- **Timer race.** With `ManageGtdExpiry = true`, [Strategy.cs](../../../src/Bytex.Core/Trading/Strategy.cs) requests cancellation at the same deadline. At 50 ms simulated latency the venue expires the order first. Each redundant cancel receives `OrderCancelRejected` 50 ms later. This explains `tsLast` at +16 h +50 ms. The status stays `expired`. The audit reads the original events because the JSON only retains the last timestamp.
- **Exits.** Thirty trails tightened before filling and 13 filled with the original hard trigger still in place. The audit checks every update for movement in the protective direction. All 86 fills were taker fills. No rejected or denied submissions, partial fills, liquidations, outstanding commands, open orders, open positions, locked balance or strategy faults remained.

## What the simulation assumes

The HYPERLIQUID netting margin account uses 1× leverage, `MakerTakerFeeModel`, 0.015% maker and 0.045% taker fees, a 10% share of bar volume, limit-touch probability 1 and seed 42. BTC metadata gives 0.1 USDC price precision, 0.00001 BTC size increment, maximum leverage 40 and initial/maintenance rates of 2.5%/1.25%. The same snapshot applies throughout. Hourly payments use the last simulated price, usually the latest four-hour close. An intrahour mark-price history is unavailable in this run.

`tickSizePath` walks from the open to the nearer extreme, the other extreme and the close in 0.1 increments. All bars fit the 1,000,000-step bound. These intermediate prices are simulated. A stop-limit crossing at the trigger takes liquidity within its price bound. Stop-market fills use the trigger on a continuous move and the available price on a gap. This revision's `probSlippage: 1` applies to ordinary market orders. `FillStopMarket` uses the separate stop-fill probability of 1, so there is no additional one-tick penalty here.

The entire path of a candle shares its close timestamp. At 50 ms insert latency, protection submitted on an entry fill first reaches the venue **after the entry bar's path**. Two exits executed immediately on arrival. A four-hour candle cannot establish queue depth, the actual sequence of extremes or the executable price during a fast move.

| One change to the submitted configuration | Closed | Ending balance | Engine drawdown |
| --- | ---: | ---: | ---: |
| Submitted settings | 43 | 104,330.65 | 4.50% |
| `barExecution` set to `ohlcPath` | 34 | 94,148.78 | 7.53% |
| `latency` set to `00:00:00` | 44 | 104,004.79 | 4.28% |

For each sensitivity run, change only the named property in a copy and repeat the CLI command below. With just four anchors the path can jump over the limit, leaving entries to fill on a retracement. **The sign of the return reverses.** At zero latency protective orders can act inside the entry bar and the managed timer cancels 15 entries before venue expiry.

## Reproduction

Use Bytex 0.11.0 at `a0e400c3438e29dd0839bca6b081491c097606b2` with .NET SDK 10.0.405. Run the blocks in order from the repository root in PowerShell 7.3 or newer. The separate [replay project](Replay/Program.cs) uses the repository's public adapter and `MarketArchive` to import both streams without API keys. The plugin itself references only Bytex.Core.

### Build and download

```powershell
$ErrorActionPreference = "Stop"
$name = "slx202-hyperliquid-gtd-stop-breakout"
$example = (Resolve-Path "examples/community/$name").Path
dotnet build src/Bytex.Cli/Bytex.Cli.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "CLI build failed" }
dotnet build "$example/Slx202HyperliquidGtdStopBreakout.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "Plugin build failed" }
dotnet build "$example/Replay/Replay.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "Replay build failed" }

$cli = (Resolve-Path "src/Bytex.Cli/bin/Release/net10.0/bytex.dll").Path
$replay = "$example/Replay/bin/Release/net10.0/Replay.dll"
$config = "$example/backtest.json"
$work = [System.IO.Directory]::CreateTempSubdirectory("hl-breakout-").FullName
New-Item -ItemType Directory -Path "$work/plugins" | Out-Null
Copy-Item "$example/bin/Release/net10.0/Slx202HyperliquidGtdStopBreakout.dll" "$work/plugins/"
Push-Location $work
dotnet $replay fetch $config
if ($LASTEXITCODE) { throw "Catalog verification failed" }
```

Use only the plugin DLL in `plugins`. The CLI supplies shared dependencies. All relative paths in the config resolve under `$work`.

[HyperliquidHistory](../../../src/Bytex.Adapters.Hyperliquid/HyperliquidHistory.cs) uses `POST https://api.hyperliquid.xyz/info`. The public [candleSnapshot](https://hyperliquid.gitbook.io/hyperliquid-docs/for-developers/api/info-endpoint) probe on 2026-12-14 returned 5,000 BTC `4h` candles with opens from 2024-09-02 08:00 through 2026-12-14 12:00 UTC. The last candle was still forming. Starting in December leaves about 90 days of retention headroom. **Keep a verified copy of the catalog for later replays.** Once the oldest required bar rolls off, the public endpoint alone cannot reproduce this window. The importer fails on a shortened or changed sample.

| Input | Coverage in UTC | Rows | SHA-256 of canonical rows |
| --- | --- | ---: | --- |
| BTC four-hour bars | 2024-12-01 04:00 to 2026-12-14 12:00 inclusive | 4,461 | `87dd3a58b6eaad5e10cee10ae2ec0974a023c6d896bfe29e5586624aff050005` |
| BTC hourly funding | 2024-12-01 04:00 hour through 2026-12-14 11:00 hour | 17,840 | `52c8c969a69446109649d8f140a40db48c58b0fe014723322fda04f1e6af7582` |

- `candleSnapshot` uses BTC, `4h`, `startTime=1733011200000` and `endTime=1797249599999` within `req`. A close is the open plus 14,400,000 ms. Hash `close_ms,open,high,low,close,base_volume`.
- [meta and fundingHistory](https://hyperliquid.gitbook.io/hyperliquid-docs/for-developers/api/info-endpoint/perpetuals) supply the instrument and BTC rates. Start at 1733025600000 ms, end at 1797249600000 ms and advance after each full 500-row page to its newest timestamp plus 1 ms. Hash `settlement_ms,rate` with original exchange timestamps.
- Both hashes use ascending rows, invariant `G29` decimal values, ASCII, no header and LF after every row. This excludes machine-dependent catalog metadata. The tool checks the bar grid, hourly coverage, prices, volume and instrument settings before writing. Verification reads the catalog back and repeats the checks.

### Run twice and verify checkpoints

```powershell
try {
    foreach ($out in "run1", "run2") {
        dotnet $cli --plugins ./plugins backtest --config $config --output "./$out"
        if ($LASTEXITCODE) { throw "Backtest failed in $out" }
    }
    $a = "./run1/$name/result.json"
    $b = "./run2/$name/result.json"
    Get-FileHash -Algorithm SHA256 -Path $a,$b
    dotnet $replay verify $config $a $b "$example/result.json"
    if ($LASTEXITCODE) { throw "Replay audit failed" }
} finally {
    Pop-Location
}
Write-Output $work
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false --filter "FullyQualifiedName~ShippedArtifactsTests"
if ($LASTEXITCODE) { throw "Artifact tests failed" }
```

**Report identity.** The submitted file is run 1, unedited. The two raw files differ on exactly three lines. [BacktestEngine.Run](../../../src/Bytex.Backtest/BacktestEngine.cs) captures UTC wall time and a stopwatch. [ReportWriter](../../../src/Bytex.Backtest/Results.cs) always serializes `runStarted`, `runFinished` and `elapsedSeconds`. The verifier reports raw equality separately, removes exactly those three lines from comparison copies and requires all remaining bytes to match. It uses LF for the portable digest and comparison with the checked-out file.

| Comparison | SHA-256 |
| --- | --- |
| Run 1, original Windows bytes | `1635b6d05e9b1b18c30d372c255b17c2cf2d79c69f8d4ff41eb72c06405ffc0a` |
| Run 2, original Windows bytes | `2586bc5148c2edd5077fe529a7ba0f6533a7dba48be82dc11970b2dca702866d` |
| Both runs and checkpoint replay, excluding timing lines, LF | `f0766d559654bc2db0dbc8df00c6799c564139b89005b0f73baeaf9b2a80cd7f` |

**Restart coverage.** The CLI starts clean. A third streaming replay replaces the strategy 13 times, once during warm-up, six times with a resting entry and six with a working trail. Three cuts occur one hour before expiry. Each calls `Save()`, stops and removes the strategy, registers a fresh instance, calls `Load()` and checks every saved byte before restarting. The snapshot holds configuration, bounded price and funding windows, timestamps and frozen ATR. The replacement restores the local expiry timer. The engine retains order history, positions, account, venue and trailing trigger. The test covers replacing the strategy within a running engine. A complete process or venue restart is outside its scope.

**Repository tests.** All 20 `ShippedArtifactsTests` passed. The separate `ShippedExampleTests` suite passed 13 of 14 cases. At the pinned commit it reads community `result.json` as a strategy document and rejects `runId`. [PR #5](https://github.com/BYTEX-TRADE/bytex/pull/5) addresses that reader. The report follows the [community submission requirements](../README.md).
