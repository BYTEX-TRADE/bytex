# Bybit BTC perpetual funding carry

**BYBIT · BTCUSDT-PERP · hourly candles and eight-hour funding · 2024–2025 UTC**

This [Apache-2.0](../../../LICENSE) C# plugin trades a single linear perpetual. It looks for longs paying persistently high funding while price is weakening, or shorts paying funding while price is strengthening. It takes the receiving side only when the hourly trend agrees. The next settlement can reverse sign. There is no spot hedge.

[Strategy](BybitFundingCarry.cs) · [Backtest configuration](backtest.json) · [Unedited CLI report](result.json) · [Replay checks](verify/Replay.cs)

## What the account earned

The account ended flat with **101,357.78483598 USDT** from 100,000 USDT. Funding contributed 24.13% of the gain. Price exposure accounted for most of the result, and almost all of the account growth occurred in 2024.

| Component | USDT | How to check |
|---|---:|---|
| Gross price P&L | +2161.03290000 | Sell proceeds less buy cost across all 168 fills |
| Taker commissions | −1130.85344249 | Sum of `fills[].commission` |
| Net price P&L | +1030.17945751 | `currencies[0].totalPnl`, already after fees |
| Funding received, 307 credits | +352.04860523 | Positive `funding[].amount` |
| Funding paid, 43 debits | −24.44322676 | Negative `funding[].amount` |
| Net funding | +327.60537847 | All 350 payments |
| **Account change** | **+1357.78483598** | `endingBalance − startingBalance`, a **1.35778483598%** return |

At the pinned revision, [Bytex's report](../../../src/Bytex.Backtest/Results.cs) computes realized P&L from positions. The [sampled equity curve](../../../src/Bytex.Backtest/BacktestEngine.cs) also excludes funding. The exchange credits or debits cash separately. This explains why `returnPercent` is 1.0301794575100% and the last USDT curve value is 101030.17945751. Adding cumulative funding to each of the 17,545 observations reconciles the final point to the account balance.

| Measure | Value |
|---|---:|
| Maximum drawdown on the reported curve | 2762.10892666 USDT (2.681292%) |
| Maximum drawdown including funding | 2699.08762776 USDT (2.615796%) |
| Reported Sharpe / Sortino | 0.2390 / 0.3856 |
| Profit factor / mean net price P&L per position | 1.1035 / 12.26404116 USDT |
| Largest net price gain / loss | +707.46889367 / −256.99035311 USDT |
| Time in market | 2987 of 17544 hours (17.03%) |

| Group | Closed | Wins before funding | Net price P&L | Net funding | Account change (USDT) |
|---|---:|---:|---:|---:|---:|
| Long | 30 | 18 | +952.66733499 | −5.75770137 | +946.90963362 |
| Short | 54 | 18 | +77.51212252 | +333.36307984 | +410.87520236 |
| **Both** | **84** | **36** | **+1030.17945751** | **+327.60537847** | **+1357.78483598** |
| 2024 | 46 | 18 | +1020.64439740 | +226.58603239 | +1247.23042979 |
| 2025 | 38 | 18 | +9.53506011 | +101.01934608 | +110.55440619 |

Group `positions[].realizedPnl` by `entrySide` and `funding[].amount` by the sign of `quantity`. For calendar years use `tsClosed` and the payment timestamp. No position crossed year-end. The 218 orders comprise 84 entries, 34 filled stops, 50 discretionary exits and 50 canceled stops. All fills were takers. There were no liquidations, rejected orders, volume-limited fills or strategy faults.

**How sensitive is this result?** The 42.86% win rate relies on larger winners. The five best trades earned 3239.66031698 USDT before funding, more than the entire net result. Holding fills fixed, an extra basis point of cost on 2056097.1681 USDT of traded notional would cost 205.60971681 USDT. In 2025 alone it would consume 102.36547998 of the 110.55440619 USDT gain. The thresholds and horizons were set without a parameter search. Two years on one instrument provide limited evidence about future performance.

## Trading rules

1. **Build the signal.** Seed the 120-hour EMA with the first close. Update it by `2 / 121` of the difference to each new close. True range spans the current high, low and preceding close. Average the first 24 ranges, then apply Wilder smoothing with weight `1 / 24`. Wait for at least 120 consecutive hourly closes and three consecutive realized funding rates. The calculation uses `decimal` throughout.
2. **Trade only at settlement.** At 00, 08 or 16 UTC, average the last three rates, including the newly settled one. A short requires a mean of at least 0.0001 (one basis point per settlement), a positive latest rate and a close below the EMA. A long requires a nonpositive mean, a negative latest rate and a close above the EMA. A positive rate makes longs pay shorts. The asymmetric thresholds treat a day of high positive funding and a day of nonpositive funding as different crowding signals. A funding update without a matching close cannot trigger entry.
3. **Size one net position.** Let `F` be free USDT, `t` the 0.1 USDT tick, `P` the close plus one tick, and `D` three ATRs rounded up to a tick. Budget `C = D + 2t + 0.00055 × (2P + D + t)` per BTC to allow for adverse execution and both commissions. Size in BTC is the minimum of `0.0025 × F / C`, `0.35 × F / P` and 150, rounded down to 0.001 BTC. Skip sizes below the minimum lot or 5 USDT at the lower stop estimate. Market entries are immediate-or-cancel. There is no pyramiding.
4. **Protect the fill.** Place a reduce-only GTC stop-market order one D from the actual entry fill. It can execute inside the next bar. At an hourly close, flatten on a gain of at least 2.5 D, after 72 hours, or if the rolling mean turns strictly against the position. A lost stop, broken history or risk breach also requests an exit. Discretionary closes use reduce-only immediate-or-cancel orders. Retry any remainder and cancel the resting stop when flat. Wait at least 24 hours after closing before entering again.
5. **Limit losses.** Mark USDT cash plus open P&L at hourly decisions. At the UTC date change, use the prior decision's equity as the daily baseline. A 1% loss locks the rest of the day. An 8% drawdown from peak equity halts trading for the rest of the run. Both request liquidation of the strategy position. These are decision thresholds. Gaps, delays and fees can cause overshoots, and hourly drawdown misses intrahour excursions.

### Why settlement order matters

[MarketArchive](../../../src/Bytex.Data/MarketArchive.cs) stores `Bar` and `FundingRateUpdate` separately. Both event and creation times for a bar are its **next hourly boundary**. The open-stamped 00–01 UTC bar first becomes visible at 01 UTC. The configuration lists bars first because [BacktestEngine](../../../src/Bytex.Backtest/BacktestEngine.cs) preserves input order at equal creation times.

At a shared boundary the exchange first matches the completed candle against any outstanding stop. The strategy updates its indicators and waits. [SimulatedExchange](../../../src/Bytex.Backtest/SimulatedExchange.cs) then applies `−signed BTC × last price × realized rate` to any remaining position, rounded to eight USDT decimals. The simulator uses the latest trade close as a proxy for the settlement mark. [MarketDataService](../../../src/Bytex.Core/Engines/MarketDataService.cs) publishes the rate to `SubscribeFundingRates`. Only then does `OnFundingRate` decide whether to exit or enter. A new entry cannot collect the payment that triggered it.

For example, the first short opened at 08 UTC on January 6, 2024. Its first credit came eight hours later. At 16 UTC, −0.189 BTC, a 43872.1 close and a 0.0001 rate produced +0.82918269 USDT. The verifier reconstructs signed exposure from fills at every settlement and checks each payment independently.

### Execution assumptions

The BYBIT netting account uses `AccountType.Margin`, `TieredMarginModel`, 2× leverage and `MakerTakerFeeModel`. The pinned linear contract uses the [adapter's fee defaults](../../../src/Bytex.Adapters.Bybit/BybitCommon.cs) of 0.02% maker and 0.055% taker. The instrument definition freezes the tick, lot, minimum notional, market size cap and multiplier of one. These are replay assumptions. Historical user-specific fee schedules and risk brackets are unavailable.

| Position notional (USDT) | Initial floor | Maintenance | Entry fills |
|---|---:|---:|---:|
| Below 10000 | 5% | 2.5% | 22 |
| 10000 to below 20000 | 10% | 5% | 58 |
| 20000 and above | 20% | 10% | 4 |

The 2× setting imposes a 50% initial requirement across tiers. The illustrative tier boundaries were lowered after a first run to exercise all three brackets. That change left the trades and P&L unchanged. The hand-defined contract reports `marginSource` as `unrecorded`.

`ohlcPath` visits the nearer extreme first. The venue uses seed 42, a 10% bar-volume cap, zero latency and one adverse tick on ordinary market orders. [Stop-market matching](../../../src/Bytex.Backtest/OrderMatchingEngine.cs) uses the trigger when crossed continuously and the available price on a gap. All 34 stop fills in this sample were at their triggers. Same-close execution assumes an immediate reaction to public data. This replay has no historical spread, queue, mark-price or order-book reconstruction.

## Reproduce from the repository root

Use [Bytex a0e400c3438e29dd0839bca6b081491c097606b2](https://github.com/BYTEX-TRADE/bytex/commit/a0e400c3438e29dd0839bca6b081491c097606b2) with this directory present. The recorded run used Windows, PowerShell and .NET SDK 10.0.405. Run the blocks in one shell in a clean working copy with an unused `./catalog`. The utility refuses to append to a populated directory. Reports and the plugin staging directory go into a new temporary directory.

### 1. Build the plugin, CLI and verification utility

```powershell
$ErrorActionPreference = "Stop"
if (Test-Path "../.dotnet/dotnet.exe") {
    $env:DOTNET_ROOT = (Resolve-Path "../.dotnet").Path
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
    $env:DOTNET_CLI_HOME = [IO.Path]::GetFullPath("$PWD/../.dotnet_home")
    $env:NUGET_PACKAGES = [IO.Path]::GetFullPath("$PWD/../.nuget/packages")
}
$id = "slx202-bybit-funding-carry"
$dir = "./examples/community/$id"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString("N"))
$plugins = Join-Path $tmp "plugins"
New-Item -ItemType Directory -Path $plugins -Force | Out-Null
dotnet build "$dir/Slx202BybitFundingCarry.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "Plugin build failed" }
dotnet build src/Bytex.Cli -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "CLI build failed" }
dotnet build "$dir/verify" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
if ($LASTEXITCODE) { throw "Verifier build failed" }
Copy-Item "$dir/bin/Release/net10.0/Slx202BybitFundingCarry.dll" $plugins
$verify = "$dir/verify/bin/Release/net10.0/Verify.dll"
```

Stage only the strategy DLL. The CLI loads the shared assemblies and resolves the registered `slx202.bybit-funding-carry` provider. The verification executable stays outside the plugin directory.

### 2. Fetch the public data and verify the archive

```powershell
dotnet $verify fetch ./catalog
if ($LASTEXITCODE) { throw "Download or archive verification failed" }
Get-ChildItem ./catalog -Recurse -File -Filter "*.parquet" | Get-FileHash -Algorithm SHA256 | Format-List
```

[BybitData.cs](verify/BybitData.cs) pages through the public V5 [klines](https://bybit-exchange.github.io/docs/v5/market/kline) and [funding history](https://bybit-exchange.github.io/docs/v5/market/history-fund-rate) endpoints. No API key or subscription was used. Both requests use `category=linear&symbol=BTCUSDT` on `https://api.bybit.com`. The source window includes 2024-01-01 00 UTC and excludes 2026-01-01 00 UTC.

- `/v5/market/kline` uses `interval=60`, `start`, `end` and pages of up to 1000 rows. The 17,544 bar opens become closes from 2024-01-01 01 UTC through 2026-01-01 00 UTC.
- `/v5/market/funding/history` uses `startTime`, `endTime` and up to 200 rows. The 2,193 settlements run from 2024-01-01 00 UTC through 2025-12-31 16 UTC. The first arrives before the first bar. The last bar closes at the exclusive funding boundary with the strategy already flat.

The fetcher checks the symbol, response status, precision, row counts and complete timestamp grids. It checks the following SHA-256 values before writing Parquet and then reads both streams back for equality. Canonical rows are chronological, comma-separated ASCII with LF after every row and no header. Bars use close time in Unix milliseconds, OHLC with one decimal place and BTC volume with three. Funding uses settlement time in Unix milliseconds and a fractional rate with eight decimal places.

| Dataset | SHA-256 |
|---|---|
| Hourly OHLCV | `7aa106e616b549d88ca7c4868cce5f9e44f6abc23eace50b42a8c011fb6ac464` |
| Eight-hour rates | `461e3ab3ce6c2aff050cc5a25b421167336976a22cc871a64be7b92bd29832c6` |
| Bars Parquet segment | `318a0e5612c495e9a7c981f7063bf888d54eb6a2a10bcd34ca003a859e717fc9` |
| Funding Parquet segment | `149937e0710f5965879a4f528364b8db403baa2bd7951597777b84b8a0342ad5` |

Two independent fetches produced the same four hashes. Archive filenames and journal identifiers vary by write.

### 3. Run the compiled plugin twice

```powershell
dotnet run --project src/Bytex.Cli -c Release -- --plugins $plugins backtest --config examples/community/slx202-bybit-funding-carry/backtest.json --output "$tmp/run-a"
if ($LASTEXITCODE) { throw "Run A failed" }
dotnet run --project src/Bytex.Cli -c Release -- --plugins $plugins backtest --config examples/community/slx202-bybit-funding-carry/backtest.json --output "$tmp/run-b"
if ($LASTEXITCODE) { throw "Run B failed" }
$a = "$tmp/run-a/$id/result.json"
$b = "$tmp/run-b/$id/result.json"
Get-FileHash $a, $b -Algorithm SHA256 | Format-List
dotnet $verify check "$dir/backtest.json" $a $b
if ($LASTEXITCODE) { throw "Replay verification failed" }
```

**Raw files differ.** The engine obtains `runStarted` and `runFinished` from UTC wall time and `elapsedSeconds` from a stopwatch. This revision has no switch to freeze those values. The submitted [result.json](result.json) retains all three from run A. The verifier first compares raw bytes, then requires byte equality after removing exactly those three top-level numeric lines. It preserves every other byte, including whitespace and number formatting.

| Run or comparison | SHA-256 |
|---|---|
| Original run A, CRLF | `d6c28edebe6a21bf7403d02be3bd62c7f8c6e9ac23aeb2e0bef33d47dab94a63` |
| Original run B, CRLF | `6b7ce0854962dd670d3a1ce819e203a040e5d1b9b21ec350e078fed7f740d35e` |
| Both runs excluding timing, CRLF | `a7234640b02b7fdb8f13fd486f7d445df7efffc999ab06d9944efa41f12aae03` |
| Same comparison with LF line endings | `8e9b9d5c97d5faa52a1426b1a450e18e34d82530c733d742869477b5f972dc60` |

### 4. Check recovery and repository artifacts

The `check` command above also replays all 19,737 events through `BacktestEngine`. At 2024-01-06 16 UTC, with a short and a working stop, and at 2024-01-08 13 UTC, during cooldown, it calls `Save`, stops and removes the strategy, registers a fresh instance, calls `Load` and compares the saved bytes. The venue, account, orders and position cache stay resident. This tests module replacement within the engine. A process restart also requires restoration of those external records.

The checkpoint stores the funding queue, event times, EMA and ATR accumulators, previous price, entry and stop identifiers, risk distance, target, exit intent, cooldown, daily baseline, equity high, risk locks and counters. Its size is bounded by the funding window. Loading rejects incompatible settings. Duplicate or older events are ignored. A gap restarts the affected warm-up.

The restored replay matched the uninterrupted CLI result after the same timing exclusion. All 2,193 callbacks reached the strategy. Separate controls placed zero orders with bars alone and halted flat after one trade with both loss limits set to 0.25%.

```powershell
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false --filter "FullyQualifiedName~ShippedArtifactsTests"
if ($LASTEXITCODE) { throw "Artifact tests failed" }
```

`ShippedArtifactsTests` passed 20/20. At this revision the separate [ShippedExampleTests](../../../tests/Bytex.Cli.Tests/ShippedExampleTests.cs#L129) suite passed 13/14. It treats the required community `result.json` as a strategy document and rejects the report's `runId`. The loader needs to recognize community reports before that check can pass.

Keep `catalog`, the temporary directory and all build outputs outside the submission.
