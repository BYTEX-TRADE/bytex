# TwinTape · Fault-Tolerant Algorithmic Trading

Can a second BTC/USDT spot tape keep an erroneous impulse out of an execution account without disabling exits? This backtest-only C# plugin compares the same entry rule with and without confirmation. The fixtures model two venues. They do not establish independence of real exchange infrastructure. Two historical replays use the same Binance primary observations with different Bybit reference data.

[Explore the Market Integrity Research Platform](https://twintape.pages.dev/) · [Watch the product film](https://youtu.be/arI61jsKcBk)

The platform displays precomputed Bytex results. It does not execute trades or run the engine in the browser. All verification steps below work independently of the website and film.

## Reproduce

Use Bytex 1.0.1 at upstream `0cc833dadc17d5e616a2109f1c7f184541184ab8` plus this directory. Tested on Linux x64 with .NET SDK 10.0.405, Python 3.12.14, Bash, gzip, curl and GNU coreutils. All .NET package versions come from the pinned repository's Directory.Packages.props (xUnit 2.9.3, runner 3.1.3). No keys or live connections. From the repository root run

```bash
bash examples/community/bobbyxor-twintape/reproduce.sh
```

Append `--all` to include both historical studies. The first historical run requires public data downloads unless the caches described below are populated.

The default command builds and tests the plugin and lab, creates a fresh temporary catalog, runs each pair twice, compares bytes, loads TwinTape.dll via the CLI and checks ledgers independently with decimal Python. It prints the artifact directory. The script stages plugins and data outside the repository because the upstream CLI tests treat examples/**/*.json as runnable configurations or saved engine reports. For just the CLI step, use the artifact directory printed by the script from the repository root.

```bash
# Set ARTIFACTS to the printed directory before this command
cli="$PWD/src/Bytex.Cli/bin/Release/net10.0/bytex.dll"
(cd "$ARTIFACTS" && dotnet "$cli" --plugins plugins backtest --config backtest.json)
```

The auxiliary JSON arrays are stored as runs.json.gz, study.json.gz and spot.json.gz. All hashes refer to decompressed bytes. To check the archived files without a build, run from the contribution directory

```bash
root=$PWD
work=$(mktemp -d)
gzip -dc runs.json.gz > "$work/runs.json"
gzip -dc study.json.gz > "$work/study.json"
gzip -dc spot.json.gz > "$work/spot.json"
cp result.json comparison.csv "$work/"
(cd "$work" && sha256sum -c "$root/SHA256SUMS" && sha256sum -c "$root/STUDY.sha256" && sha256sum -c "$root/SPOT.sha256" && python3 "$root/verify.py" && python3 "$root/check_study.py")
```

The checked-in result.json is the CLI recovery report. Compare fills, balances, fees and drawdown. Wall times and elapsed time vary. SHA256SUMS covers the deterministic input and output bundle runs.json and comparison.csv. Use the archive check above. The lab passes Guard=false and true to the same TapeConfig. Set payload.guard to false in a separate config to replay the baseline via CLI.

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

Lab/Program.cs generates six deterministic one-minute candles per primary path from 2025-01-01 00:00 through 00:06 UTC. No RNG. High and low are endpoint extrema, volume 2 BTC. The input log records UTC close seconds and arrival milliseconds. REF normally arrives at close, SIM one second later. BacktestEngine sorts by CreatedTime then insertion order. At the first SIM callback for a new close, use only REF already delivered for exactly that EventTime. A tie must arrive before SIM to qualify. No retroactive orders. The stale fixture arrives two seconds after close, so the deadline sees missing data and the late arrival flags the next interval. Repeated or older REF invalidates that interval. Clear the buffer after each decision. Resume on the first clean matching impulse. Ignore repeated SIM timestamps. A future or off-grid primary event is quarantined before updating the last accepted timestamp. Other invalid new primary candles force an exit or veto. Any nonterminal order for this strategy and side prevents another submission, including an initialized order still awaiting simulated venue delivery. On an unsafe primary during a pending buy the strategy requests cancellation and retains the exit requirement if that buy fills anyway. Unwind requires another primary callback. The published comparisons use zero added latency. The delayed-order tests are separate stress cases.

The primary candidate is a completed green body of at least 50 bp measured from open. Require the same REF impulse and absolute close spread at most 20 bp of REF. Reject revisions, invalid price ranges, non-minute times and ages outside 0–1 s. A fresh primary is required in both arms. The spike harness changes only the observed SIM close at minute three to 51,000. The exchange still fills the baseline at 50,050. Other fixtures exercise actual synthetic bar delivery. Reverse insertion tests preserve arrival timestamps.

One long at a time, 0.01 BTC market buy when flat. Close on a red SIM candle, a 1% close loss from the position’s average fill price, five minutes since the fill, or a gap or invalid new primary bar. All exit checks operate during REF failure. Two netting cash accounts start with 5,000 USDT each. Only SIM trades. Returns use combined capital. Bytex example spot fees are 10 bp per fill, OHLC path, no extra friction beyond native candle matching. For these market orders, Bytex OrderMatchingEngine.Take uses the midpoint from close toward the high on buys or low on sells, rounded to the nearest tick with ties to even. For the synthetic bullish buys and bearish exits this equals the close. Historical candles can have wicks. The exit requires working SIM data and execution. It is neither a hard price stop nor a bound on gap losses. No live deployment, partial fill handling or primary outage protection is claimed.

## Findings

Across 14 deliberately selected paths each arm saw 42 candidates. Both ignore one repeated primary callback per repeat-primary run. This proves deduplication, though a position check could also prevent a second order. The guard blocked 15 candidates (10 missing at deadline, two divergent, one duplicate, one reordered and one disagreement). Of those, 13 were targeted fault attempts and two were legitimate differences (basis and disagreement). Only the spike fabricated a primary impulse. Missing confirmation can suppress genuinely valid trades.

| Path | Baseline fills | Guard fills | Baseline net USDT | Guard net USDT |
|---|---:|---:|---:|---:|
| Clean | 6 | 6 | -18.015 | -18.015 |
| Spike | 6 | 4 | -13.5105 | -12.01 |
| Recovery | 6 | 4 | -18.015 | -12.01 |
| Legitimate basis | 6 | 4 | -9.024 | -12.01 |

In recovery the first sell fills at 00:02:01 without REF. The 00:03 entry is blocked and the 00:05 entry proceeds. Final value 9,987.99 USDT, fees 2.01 USDT, maximum drawdown 12.01 USDT (0.1201%). See comparison.csv for every pair and runs.json for shared candidates, decisions, fills and equity. The basis veto forfeits 2.986 USDT. These short scripted paths test behavior only. Most moves reverse by construction. Lower activity alone can reduce losses. No profitability claim follows. Common-mode errors can pass both checks.

Developed with OpenAI Codex assistance for implementation, fixtures, validation and documentation. The automated checks above describe the verification procedure and its outputs.

## Historical study and random controls

From the repository root run

```bash
bash examples/community/bobbyxor-twintape/reproduce.sh --history
```

This includes the synthetic checks. Allow about 50 MB for source downloads. Set TT_HISTORY_DIR to an absolute writable cache directory to reuse the original Binance.csv and Bybit.csv. No keys are needed. The offline check above verifies the saved accounting without historical downloads.

### Provenance and assumptions

FIIT STU, [public research replication repository](https://github.com/fiit-ba/ML-for-arbitrage-in-cryptoexchanges/tree/777978d4810a38afe4bc457aeece1486e5c93d10/article_dataset), MIT repository license, copyright 2024 FIIT STU. Cite K. Okasová and K. Košťál, “Using Machine Learning for Predicting Arbitrage Occurrences in Cryptocurrency Exchanges,” IEEE ICBC, Dublin, 2024, pp. 1–7. This uses the refreshed article dataset. See the repository README for updated paper information. Raw files are fetched on demand for research. No third-party implementation is included.

- Binance_data_BTCUSDT_1m.csv SHA-256 `bdfc3c530f565ef7b520ea970d3d25803ef2ea97c195e26979acf5aca5039123`
- Bybit_data_BTCUSDT_1m.csv SHA-256 `d535abdff2a58a7b5d747466f68c9e7bb652aadaf36b19135fdd66409a2f7a44`

history.py requires 10,080 consecutive bars per venue with positive volume and consistent OHLC. Use the first full week of March 2024, from March 1 inclusive to March 8 exclusive UTC. Interpret dateTime as open milliseconds, add 60 seconds for the completed candle and ignore local date strings. Simulate arrival at close for Bybit and one second later for Binance. Use example instrument precision (two price and six size decimals). No interpolation or resampling.

The archive's connectors document Binance futures and Bybit linear markets. The archive alone cannot independently establish the exact product for every row. The experiment maps these historical prices to cash simulation with the same fees, size and risk checks as above. It omits funding, margin, depth, separate slippage modeling and measured arrival times. Execution against a completed candle is a model, with no guarantee that price was available one second later. Treat this as a two-exchange signal replay, with no claim of spot provenance, production performance or real exchange faults.

### Matched control

```mermaid
flowchart TD
    Bars[Common observations] --> Candidates[Candidate timestamps before position checks]
    Candidates --> Base[Baseline]
    Candidates --> Gate[Reference gate]
    Candidates --> Shuffle[Seeded shuffle without replacement]
    Gate --> Budget[Count vetoes, realized blocks and orders]
    Budget --> Shuffle
    Shuffle --> Match[Retain first 16 matching activity]
    Base --> Ledger[Independent decimal reconciliation]
    Gate --> Ledger
    Match --> Ledger
```

study.json includes 14 synthetic paths and one historical window. Seed -1 denotes baseline, 0 denotes TwinTape. For each scenario shuffle candidate times with System.Random seeds 1 through 500 in order and veto exactly the guard's signal-level veto count. Retain the first 16 draws matching actual blocked entries and order count. An occupied position can make a veto irrelevant. No selection uses P&L. All trades execute through Bytex. The guard and baseline are causal. The matched control uses full-window counts for retrospective comparison only. Repeated masks are possible, especially on short fixtures. See Lab/Study.cs and check_study.py. A wait on a candidate indicates an existing position.

| March 1–7 BTCUSDT | Baseline | TwinTape |
|---|---:|---:|
| Candidates | 19 | 19 |
| Blocked | 0 | 5 |
| Orders / fills | 32 / 32 | 26 / 26 |
| Fees USDT | 20.53234150 | 16.65281540 |
| Net USDT | -23.05644150 | -24.96081540 |
| Net percent | -0.230564415 | -0.249608154 |
| Maximum drawdown USDT | 26.71900490 | 24.96081540 |

Four reference moves fell below the threshold and one spread exceeded tolerance. None is labeled an exchange malfunction. The guard reduced drawdown and fees but lost 1.90437390 USDT more than baseline. Median random net was -24.86416305 USDT. Seven controls did worse than the guard and nine did better. One week, 19 candidates and 16 controls provide weak evidence. The experiment does not establish superior selection or profitability.

### Verification

Run the script on the stated pin before comparing results. The 29 xUnit checks include tied arrival order, stale delivery, revisions, repeated events, primary gaps, timer and close-loss exits and sampling. The Python checks reconcile all 288 retained study ledgers with --all and recompute historical candidates from both normalized inputs. The extended verifier independently rebuilds the historical fill times, sides, quantities and midpoint prices including the time and loss exits. The source and output pins are intentionally separate. Review any engine change before refreshing either.

## Exchange spot replication

Run `bash examples/community/bobbyxor-twintape/reproduce.sh --all` for all evidence or use `--spot` for synthetic and spot. Set TT_SPOT_DIR to a separate absolute cache path to reuse verified .bars files. Use permitted access only. Exchange terms and local availability apply. Public download does not confer a redistribution license. Retrieve raw data locally with spot.py. The repository includes derived decisions and account measurements.

Same week and parameters as above. Binance BTCUSDT spot daily one-minute klines from data.binance.vision (seven ZIPs with publisher checksums), Bybit V5 market/kline category spot BTCUSDT from api.bybit.com (11 bounded requests, reversed within pages). Preserve venue OHLCV decimals and check uninterrupted UTC minute opens for all 10,080 pairs. Modeled close availability and order timing follow the archive experiment. Normalized SHA-256 pins follow.

- Binance `c60b6941ae927a5bff8aa7e6850abb72983e605752c3b18842af626b5485cc7a`
- Bybit `e98a21a72272e7259db52c935a619ac88960d279f12f5f395a57daa7550a5c63`

| Spot study | Baseline | TwinTape |
|---|---:|---:|
| Candidates / vetoes | 19 / 0 | 19 / 1 |
| Fills | 32 | 30 |
| Fees USDT | 20.53234150 | 19.31230430 |
| Ending balance USDT | 9976.94355850 | 9981.16599570 |
| Maximum drawdown USDT | 26.71900490 | 22.49656770 |

One spread veto improved net by 4.22243720 USDT. Both arms lost money. Median matched net was -20.87412605 USDT. Fifteen controls did worse and one tied. Masks can repeat. This is a sensitivity check on reference choice. All Binance OHLCV values matched the archive numerically while all Bybit closes differed. These overlapping windows cannot count as independent evidence. Actual delivery delays and fault labels are unknown.
