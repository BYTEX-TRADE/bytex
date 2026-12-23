# Gate BTC perpetual · Adaptive maker schedule

A failed break of the first six hours' range can leave traders on the wrong side of a move back toward the midpoint. This example takes the other side and gives each entry and exit four hours to earn Gate's maker rebate.

**The execution saved fees, but the strategy lost money.** The simulated account ended at **95,773.57802406 USDT** from 100,000 USDT. The maker rebate exceeded taker fees by **440.98843994 USDT**. Price losses alone were 4,660.08049 USDT.

## Signal and risk

All times are UTC bar closes. The market is `bx-market:v2/GATE/BTC_USDT`, a linear USDT-settled perpetual. The input series is `bx-candle:v2/GATE/BTC_USDT/hour/1/last/provider`.

1. Form the range from the bars closing at 01:00 through 06:00. Require six consecutive bars.
2. At 07:00 through 12:00, buy if the low breaks below the range and the close returns strictly inside its lower half. Sell short on the mirror image in the upper half. Skip bars that break both extremes. Allow one entry per UTC day.
3. Require a published funding settlement no more than nine hours old. Skip a direction that would pay over 1 bp at that last rate. The simulator separately applies actual settlements to the open quantity at the last traded price.
4. Set the invalidation level half a range width beyond the broken edge. Size in BTC as the smaller of 300 USDT divided by distance from signal close to invalidation and 25,000 USDT divided by signal close. Round down to 0.0001 BTC.
5. Once the entry instruction finishes, route a reduce-only exit for the entire position on a close at or through the midpoint, at or beyond invalidation, or by 20:00. The scheduled exit can take another four hours. The 300 USDT budget sizes the trade. It cannot cap losses during execution, gaps or adverse moves.

## Execution

`GateAdaptiveMakerPlugin` registers the strategy and two providers under `slx202.gate`. The backtest loads `AdaptiveMakerSchedule` through `IRuntimeModuleProvider` in [backtest.json](backtest.json). A trading node can use the same name and payload through `IOrderScheduleProvider`. The strategy also implements `INeedsOrderSchedules`. The host keeps the explicit schedule when present and installs the fallback otherwise.

Both sides use market parents addressed to `ADAPTIVE-MAKER`. A completed instruction remains `Initialized` in the cache. Only its `-E1`, `-E2`, … children reach the simulated venue. The strategy waits for the previous instruction to finish. Compact IDs leave room for these suffixes within Gate's 28-byte limit. The adapter adds the `t-` prefix.

- Quote immediately, then at each hourly close. Target cumulative quantities of 25%, 50%, 75% and 100%. Subtract actual child fills before rounding down with `MakeQuantity`. Defer sub-minimum slices.
- Place a post-only GTC limit below the close for buys and above it for sells. Recompute ATR from up to 14 completed bars. Start at 6% of ATR and narrow to 4.5%, 3% and 1.5%, with a one-tick minimum. A submitted quote first competes on the next bar.
- Wait for the resting child's terminal event before replacing it. Partial fills reduce the next slice. Rejected quotes roll into the next target. At hour four cancel any resting limit and cross only the residual with `SpawnMarket`. Each child inherits the parent's reduce-only flag. Canceling a parent retires its work and cancels its outstanding child.

## Results

[The original CLI report](result.json) covers 2026-06-26 01:00:00 through 2026-12-13 00:59:59 UTC. Gate's public futures API supplied the contract, **4,080 hourly candles** and **510 eight-hour settlements**. The run used netting, USDT margin, 2× leverage, `ohlcPath`, seed 11, zero latency, fill-on-limit probability 1, slippage probability 0 and a 10% bar-volume cap. No fill hit that cap in the reported run.

| Child execution | Fills | Fill share | Notional (USDT) | Signed commissions (USDT) |
| --- | ---: | ---: | ---: | ---: |
| Maker at −1 bp | 757 | 99.21363041% | 4,676,430.42951 | −467.64304296 |
| Taker at +7.5 bp | 6 | 0.78636959% | 35,539.47068 | +26.65460302 |
| Total | 763 | 100% | 4,711,969.90019 | −440.98843994 |

Maker fills accounted for 99.24576193% of notional. Charging every observed fill at the taker rate, rounded per fill, costs 3,533.97742521 USDT. The fee difference is **3,974.96586515 USDT**. This comparison holds times, quantities and prices fixed. Immediate market execution would have different prices and exposure.

| Check | Observed |
| --- | ---: |
| Engine iterations / order events | 4,590 / 3,748 |
| Orders / parent instructions / spawned children | 1,016 / 202 / 814 |
| Post-only children / canceled limits / market sweeps | 808 / 51 / 6 |
| Rejections / denials / liquidations / module faults | 0 / 0 / 0 / 0 |
| Closed positions / open positions | 101 / 0 |
| Long / short | 54 / 47 |
| Wins / losses / win rate | 49 / 52 / 48.51485149% |
| Position P&L after fees / engine return | −4,219.09205003 USDT / −4.21909205003% |
| Funding payments / net funding | 107 / −7.32992588 USDT |
| Account change / account return | −4,226.42197594 USDT / −4.22642197594% |
| Maximum drawdown | 5,262.83365115 USDT / 5.243837324145027% |
| Sharpe / Sortino | −2.157897352649861 / −2.61480633515952 |
| Profit factor / expectancy | 0.630405260430898 / −41.77318861415842 USDT |

The ending balance reconciles exactly from signed fill notionals, commissions and funding. The report's position P&L excludes funding and rounds each closing fill to settlement precision. That leaves a 0.00000003 USDT difference from the account calculation. Gate supplied the contract fee rates at capture time. Fills and rebates are simulated. Hourly OHLC data cannot establish live queue priority, fee tier eligibility or actual execution quality.

## Reproduce

Use .NET 10 (verified with SDK 10.0.405) at engine revision `a0e400c3438e29dd0839bca6b081491c097606b2` with this directory present. Run PowerShell from the repository root. The first block shows the local SDK, NuGet cache and proxy used for this run. Adjust those paths for another environment.

```powershell
$env:PATH = "d:\Bytex\.dotnet;$env:PATH"
$env:DOTNET_ROOT = "d:\Bytex\.dotnet"
$env:DOTNET_CLI_HOME = "d:\Bytex\.dotnet_home"
$env:NUGET_PACKAGES = "d:\Bytex\.nuget\packages"
$env:HTTP_PROXY = "http://127.0.0.1:7897"
$env:HTTPS_PROXY = "http://127.0.0.1:7897"
```

Use a fresh external directory for acquisition. Gate requires no API key for these endpoints. Its rolling 180-day funding limit excludes the pinned start after **2026-12-23 01:00 UTC**. Keep the resulting `catalog` directory for offline replay. Once the window expires, point `$work` at the directory containing that archived catalog and skip the `fetch` line.

```powershell
$entry = (Resolve-Path 'examples/community/slx202-gate-adaptive-maker-schedule').Path
$work = Join-Path $HOME 'bytex-runs/gate-schedule-20261213'
$cli = Join-Path $PWD 'src/Bytex.Cli/bin/Release/net10.0/bytex.dll'
$plugin = Join-Path $entry 'bin/Release/net10.0'
$config = Join-Path $entry 'backtest.json'
$verify = Join-Path $entry 'verify/bin/Release/net10.0/Verify.dll'

dotnet build src/Bytex.Cli/Bytex.Cli.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false
dotnet build "$entry/Slx202GateAdaptiveMakerSchedule.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
dotnet build "$entry/verify/Verify.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
dotnet $verify fetch $work
dotnet $verify verify $work
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false --filter "FullyQualifiedName~ShippedArtifactsTests"
```

To run the CLI separately, use the external directory as the working directory so `./catalog` resolves correctly.

```powershell
Push-Location $work
try {
    dotnet $cli --plugins $plugin backtest --config $config --output ./reports
    Get-FileHash ./reports/gate-adaptive-maker/result.json
} finally {
    Pop-Location
}
```

## Evidence and limits

- The input SHA-256 is `DC8CF68A304C547F523CE563D5635F2814B89A0ABC70E6ABC4695B4F358655CA`. The verifier hashes UTF-8 bar strings, then settlement timestamps in nanoseconds and rates, joined with LF. It checks the instrument terms separately.
- [Verify](verify/Program.cs) runs the CLI twice. All six CSV reports match byte for byte. It compares every JSON field except the wall-clock fields `runStarted`, `runFinished` and `elapsedSeconds` against the second run, the submitted report and the in-process engine. The compact trading JSON has SHA-256 `66A51D3CC7AB0D5243C4BBC73D639C8B6943DA3B1B36118B9ABC935DDB8DEAED`. The original report retains all three timings.
- At 2026-06-28 13:00 UTC a parent was partially executed with child `O202606281000001115-E4` resting. The verifier saves both modules, replaces them, loads their state and checks both snapshots byte for byte. It keeps the venue and cache in memory. Continuing through the sweep reproduces the same trading JSON.
- A separate fallback test cancels a parent with a resting child, then advances six hours. Both orders are canceled and no further child appears.
- A separate participation stress test filled 0.0776 of 0.1553 BTC. This simulator revision rejected the single-order cancellation after the partial fill, while its matching engine still held the balance. The schedule waited until the child filled at 13:00 UTC, then swept 0.1553 BTC to complete the 0.3106 BTC parent. An unconfirmed cancellation can delay completion past the target horizon. Sending another order against those same leaves could overfill the parent.

## AI disclosure

OpenAI Codex assisted with the strategy design, C# implementation, verification and documentation. The report was generated by the Bytex CLI from the Gate catalog.
