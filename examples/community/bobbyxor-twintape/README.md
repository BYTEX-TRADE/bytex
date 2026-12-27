# TwinTape · Fault-Tolerant Algorithmic Trading

Can a second BTC/USDT spot tape keep an erroneous impulse out of an execution account without disabling exits? This backtest-only C# plugin compares the same entry rule with and without confirmation. The fixtures model two venues. They do not establish independence of real exchange infrastructure.

## Reproduce

Use Bytex 1.0.1 at upstream `0cc833dadc17d5e616a2109f1c7f184541184ab8` plus this directory. Tested on Linux x64 with .NET SDK 10.0.405, Python 3.12.14, Bash and GNU coreutils. All .NET package versions come from the pinned repository's Directory.Packages.props (xUnit 2.9.3, runner 3.1.3). No keys or live connections. From the repository root run

```bash
bash examples/community/bobbyxor-twintape/reproduce.sh
```

This builds and tests the plugin and lab, creates a fresh temporary catalog, runs each pair twice, compares bytes, loads TwinTape.dll via the CLI and checks ledgers independently with decimal Python. It prints the artifact directory. For just the plugin run, from this directory with a fresh catalog path

```bash
dotnet build Plugin -c Release
dotnet run --project Lab -c Release -- --catalog > /tmp/twintape-runs.json
mkdir -p plugins/TwinTape
cp Plugin/bin/Release/net10.0/TwinTape.dll plugins/TwinTape/
dotnet run --project ../../../src/Bytex.Cli -c Release -- --plugins plugins backtest --config backtest.json
```

The checked-in result.json is the CLI recovery report. Compare fills, balances, fees and drawdown. Wall times and elapsed time vary. SHA256SUMS covers the deterministic input and output bundle runs.json and comparison.csv. Verify in this directory with `sha256sum -c SHA256SUMS`. The lab passes Guard=false and true to the same TapeConfig. Set payload.guard to false in a separate config to replay the baseline via CLI.

## Data and timing

```mermaid
flowchart LR
    SIM[SIM bars] --> Exchange[Bytex matching]
    SIM --> View[Primary observation]
    View --> Signal[Impulse]
    REF[REF bars] --> Gate[Alignment and agreement]
    Signal --> Gate
    Signal --> Baseline[Baseline]
    Gate --> Orders[SIM orders]
    Baseline --> Orders
    SIM --> Exit[Red candle exit]
    Exit --> Orders
    Orders --> Exchange
```

Lab/Program.cs generates six deterministic one-minute candles per primary path from 2025-01-01 00:00 through 00:06 UTC. No RNG. High and low are endpoint extrema, volume 2 BTC. The input log records UTC close seconds and arrival milliseconds. REF normally arrives at close, SIM one second later. BacktestEngine sorts by CreatedTime then insertion order. At the first SIM callback for a new close, use only REF already delivered for exactly that EventTime. A tie must arrive before SIM to qualify. No retroactive orders. The stale fixture arrives two seconds after close, so the deadline sees missing data and the late arrival flags the next interval. Repeated or older REF invalidates that interval. Clear the buffer after each decision. Resume on the first clean matching impulse. Ignore repeated SIM timestamps.

The primary candidate is a completed green body of at least 50 bp measured from open. Require the same REF impulse and absolute close spread at most 20 bp of REF. Reject revisions, invalid price ranges, non-minute times and ages outside 0–1 s. A fresh primary is required in both arms. The spike harness changes only the observed SIM close at minute three to 51,000. The exchange still fills the baseline at 50,050. Other fixtures exercise actual synthetic bar delivery. Reverse insertion tests preserve arrival timestamps.

One long at a time, 0.01 BTC market buy when flat. Close on a red SIM candle even during REF failure. Two netting cash accounts start with 5,000 USDT each. Only SIM trades. Returns use combined capital. Bytex example spot fees are 10 bp per fill, OHLC path, observed same-close market fills, no extra friction. The exit requires working SIM data and execution. It is neither a hard price stop nor a bound on gap losses. No live deployment, partial fill handling or primary outage protection is claimed.

## Findings

Across 14 deliberately selected paths each arm saw 42 candidates. Both ignore one repeated primary callback per repeat-primary run. This proves deduplication, though a position check could also prevent a second order. The guard blocked 15 candidates (10 missing at deadline, two divergent, one duplicate, one reordered and one disagreement). Of those, 13 were targeted fault attempts and two were legitimate differences (basis and disagreement). Only the spike fabricated a primary impulse. Missing confirmation can suppress genuinely valid trades.

| Path | Baseline fills | Guard fills | Baseline net USDT | Guard net USDT |
|---|---:|---:|---:|---:|
| Clean | 6 | 6 | -18.015 | -18.015 |
| Spike | 6 | 4 | -13.5105 | -12.01 |
| Recovery | 6 | 4 | -18.015 | -12.01 |
| Legitimate basis | 6 | 4 | -9.024 | -12.01 |

In recovery the first sell fills at 00:02:01 without REF. The 00:03 entry is blocked and the 00:05 entry proceeds. Final value 9,987.99 USDT, fees 2.01 USDT, maximum drawdown 12.01 USDT (0.1201%). See comparison.csv for every pair and runs.json for shared candidates, decisions, fills and equity. The basis veto forfeits 2.986 USDT. These short scripted paths test behavior only. Most moves reverse by construction. Lower activity alone can reduce losses. No historical inference, calibrated thresholds or profitability claim follows. Common-mode errors can pass both checks.

Developed with OpenAI Codex assistance for implementation, fixtures, validation and documentation. Author review and independent reproduction remain part of submission preparation.
