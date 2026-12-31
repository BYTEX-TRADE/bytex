# Newsit

Built for the [BYTEX Trading Engine Hackathon](https://dorahacks.io/hackathon/bytex-trading-engine/detail) · Community Track.

## What it is

Newsit is a news-driven BTC perpetual trading strategy built in C# for the BYTEX Engine. It tests whether a significant negative price reaction to a scheduled public economic announcement continues after the initial volatility.

## The problem

Economic announcements such as CPI, employment reports and Federal Reserve decisions can move the crypto market quickly. However, a price drop immediately after a release may be temporary. Entering without considering recent volatility, execution timing, liquidity and trading costs can turn an apparent opportunity into a loss.

## The solution

Newsit turns the market's observed reaction into a measurable trading rule. It waits for completed price data, compares the move with recent volatility, and opens a simulated short only when the signal and execution conditions qualify. Otherwise, it abstains.

This approach makes each decision and outcome reproducible in BYTEX, without relying on privileged information or predicting news before publication. Newsit is a backtest-only research strategy.

## How it works

```text
Public release timestamp
         ↓
Completed hourly price observation
         ↓
Volatility-normalized downside signal
         ↓
Delayed minute-level liquidity check
         ↓
Simulated short or no trade
         ↓
24-hour exit and recorded results
```

### Market and strategy parameters

| Parameter | Submitted configuration |
| --- | --- |
| Market | Linear BTC-USD perpetual, `SIM/BTCUSD-PERP` |
| Venue | BYTEX simulated margin venue |
| Account currency | USD |
| Signal data | Completed 1-hour OHLCV candles |
| Execution data | Observed 1-minute OHLCV candles |
| Funding input | Timestamped perpetual funding-rate events |
| Initial account balance | 10,000 USD |
| Direction | Short-only |
| Signal observation | 1 full hour after the first hourly boundary at or after release |
| Minimum history | Contiguous hourly closes from 168 hours before the anchor through decision |
| Volatility window | 24 pre-release hourly log returns |
| Shock threshold | Standardized return ≤ −0.5 |
| Entry delay | 1 hour after decision, plus 1 minute |
| Target exposure | 750 USD, rounded down to 0.001 BTC |
| Holding period | 24 hours from actual entry |
| Exit allowance | Up to 15 subsequent minutes for an observed, sufficiently liquid exit |
| Maximum simultaneous positions | 1 |
| Maximum participation | 10% of observed execution-bar volume |
| Default leverage | 1× |
| Modeled commission | 0.075% (7.5 basis points) per fill |
| Fill model | Native BYTEX close-only market execution, adverse half-wick pricing |
| Additional random slippage probability | 0 |
| Engine fill-model seed | 42 |

The submitted parameters are fixed in [backtest.json](backtest.json), [instrument.json](instrument.json) and [Strategy/MinuteExecution.cs](Strategy/MinuteExecution.cs). The optional historical research uses separately generated configurations.

### Entry conditions

Let `r` be the UTC publication time and `H` one hour. The anchor `a = floor(r/H) × H` is the last completed hourly close at or before publication. The decision time is `d = ceil(r/H) × H + H`.

1. Require valid positive closes at every hourly timestamp from `a − 168H` through `d`. Missing observations are not filled artificially.
2. Compute the sample standard deviation `σ` of the 24 hourly log returns ending at the anchor.
3. Measure the observed log return `m = ln(close[d] / close[a])`.
4. Normalize the move: `z = m / (σ × sqrt((d − a)/H))`. Zero volatility produces no actionable shock.
5. Qualify only a negative move with `z ≤ −0.5`. A positive or weak response does not open a position.
6. Wait until `d + 1 hour + 1 minute`. Require an actual minute bar at that exact timestamp, sufficient volume, a flat portfolio, and enough remaining backtest time for the full holding period and exit allowance.
7. Submit a simulated immediate-or-cancel market sell. If the entry minute is missing or its volume is insufficient, skip the event instead of moving the entry to a more favorable price.

For example, an announcement at 13:30 UTC has a 13:00 anchor, 15:00 decision and 16:01 entry opportunity. Because the anchor precedes publication, a non-hourly announcement can include part of the pre-release hour in the measured move. The score is therefore not a pure causal measure of the news.

### Position sizing, exit and risk rules

The quantity is calculated from information available at decision time:

```text
quantity_btc = floor((750 / decision_close_usd) × 1000) / 1000
```

At a decision close of 30,000 USD, the target quantity is 0.025 BTC. This is a target notional, not a fixed actual fill value. The actual execution price may differ.

The strategy does not pyramid or reverse a position. An event whose entry overlaps an existing planned holding window is skipped. It closes the short 24 hours after entry on an observed minute candle with enough volume. If that minute is missing or too thin, the exit can wait for the next eligible observed minute, up to 15 minutes. A position that remains unresolved fails verification rather than being silently treated as closed.

The 10% participation limit applies to the entry and exit quantity. The BYTEX account uses 1× modeled collateral with a 10,000 USD starting balance. The strategy has no guaranteed stop-loss or intrabar protection; adverse moves, missing liquidity and funding costs can cause losses. It refuses to start with a live clock.

#### Fill and funding assumptions

The native simulator's close-only market execution uses the adverse half of the candle wick:

- Sell fill: `(close + low) / 2`.
- Buy fill: `(close + high) / 2`.

The configured percentage commission is 7.5 bps per fill; historical sensitivity runs also use 15 bps. Price degradation is separately determined by the candle-based fill model. Funding events are imported into the BYTEX catalog and applied during open positions. The engine uses its most recent market mark and currency rounding; the independent historical ledger also calculates funding at the recorded oracle settlement price. No historical order-book liquidity, fee tier or executable live price is implied.

## Build and reproduce the submitted backtest

### Requirements

- Git
- .NET 10 SDK (verified with **10.0.405**)
- Python 3.10 or newer
- BYTEX Engine commit [0cc833dadc17d5e616a2109f1c7f184541184ab8](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8)

The generated-data backtest requires no exchange API key, wallet, paid market-data subscription or Python third-party package. Initial .NET restore may require internet access.

Clone the community entry:

```sh
git clone --branch community/newsit https://github.com/Agozie180/bytex.git
cd bytex
python3 examples/community/agozie180-newsit/scripts/judge.py all
```

On Windows PowerShell, after cloning and entering the directory:

```powershell
py -3 examples/community/agozie180-newsit/scripts/judge.py all
```

If working from the standalone Newsit repository rather than the BYTEX fork, follow [STANDALONE.md](STANDALONE.md) to place the source into `examples/community/agozie180-newsit/` at the pinned engine revision.

### Build the C# strategy and load the plugin

From the BYTEX repository root:

```sh
dotnet build -m:1 -c Release examples/community/agozie180-newsit/Strategy/NewsitV3.csproj
python3 examples/community/agozie180-newsit/scripts/judge.py build
```

The second command builds the CLI, the strategy checks and funding importer, runs all 14 checks, and places the compiled `NewsitV3.dll` in `.newsit-community/plugins/`. The configuration loads the `NewsitV3.MinuteExecutionStrategy` type using BYTEX's `bytex.importable` provider.

### Generate and import the data

The submitted fixture is **synthetic**, with illustrative publication times from **2020-01-01 00:00 UTC to 2020-01-23 00:00 UTC**. These dates do not represent actual news releases or market prices.

```sh
python3 examples/community/agozie180-newsit/scripts/fixture.py
python3 examples/community/agozie180-newsit/scripts/judge.py prepare
```

The generator uses alternating ±5 USD hourly closes around 10,000 USD, explicit price impulses, 250 BTC hourly volume and deliberately constructed minute execution windows. Eligible minute bars normally carry 5 BTC volume; thin examples carry 0.02 BTC. Synthetic hourly funding events use a rate of 0.00001. The generator is formula-driven; the engine's deterministic fill seed is 42.

| Generated input | Records | SHA-256 |
| --- | ---: | --- |
| fixture-hour.csv | 529 | `750c42ec452fa9bdd49ef6cee2be01df9a04d47572ff02fb0591ca1ff5134660` |
| fixture-minute.csv | 11 | `9da67fd0e282a72802e80d451229ad45f6557ded16bac3eec626422f11c8e55b` |
| fixture-funding.csv | 528 | `8830fa4b861383805128c2161876ab48edfdf5779cd6f05d3a6813e0eb2d8f5d` |

The preparation command compares the generated input manifest with [evidence/fixture-input.json](evidence/fixture-input.json), registers the instrument, imports both candle series and funding data to `.newsit-community/catalog-fixture`, and checks catalog integrity.

### Run the engine

The direct BYTEX CLI command, after building and preparing the catalog, is:

```sh
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll --plugins .newsit-community/plugins backtest --config examples/community/agozie180-newsit/backtest.json --output .newsit-community/reports
```

For automated verification against the committed result, execute:

```sh
python3 examples/community/agozie180-newsit/scripts/judge.py run
```

This runs the engine twice and checks the decision log, execution timestamps, fill prices, volume limits, funding receipts and flat final positions. It compares both economic results with the submitted [result.json](result.json); wall-clock run timestamps and elapsed duration are excluded from equality checks.

## Evidence

### Backtest result

The following figures come from the actual BYTEX Engine using the generated fixture above. All monetary values are in USD.

| Metric | Result |
| --- | ---: |
| Starting balance | 10,000.00 |
| Ending balance | 10,004.61 |
| Account cash change | +4.61 |
| Account return | +0.0461% |
| Engine realized P&L | +4.62 |
| Total modeled commissions | 3.35 |
| Maximum marked drawdown | 24.74 |
| Maximum marked drawdown (%) | 0.2469% |
| Closed positions | 3 |
| Winning / losing positions | 2 / 1 |
| Total fills | 6 |
| Funding receipts | 72 |
| Open positions at end | 0 |
| Faulted strategies | 0 |

Realized P&L and account cash change differ by one cent in the engine's accounting. These are deterministic synthetic test results, not evidence of market profitability.

### Decision cases

| Fixture event | Verified result |
| --- | --- |
| FIX-01-short | Qualified downward impulse; short submitted |
| FIX-02-overlap | Existing holding window; skipped |
| FIX-03-upward | Positive reaction; rejected by short-only rule |
| FIX-04-thin | Entry quantity exceeds participation limit; skipped |
| FIX-05-no-entry | Exact execution minute missing; skipped |
| FIX-06-delayed-exit | Short opened; illiquid exit minute delayed by one minute |
| FIX-07-adverse | Short opened and lost money as the price rose |

The original verification run recorded 14 passing C# signal checks and two matching economic engine runs. See [evidence/verification.txt](evidence/verification.txt) and [evidence/verification.json](evidence/verification.json).

The engine produces the following files under `.newsit-community/reports/newsit-synthetic-fixture/`:

- `result.json`: account, position, order, execution and performance data.
- `fills.csv`: simulated order fills.
- `positions.csv`: closed-position records.
- `funding.csv`: funding settlements.
- `tearsheet.html`: visual engine report.

The decision log is `.newsit-community/logs/backtest-reports.log`. The checked-in result is the original engine JSON, not a manually assembled summary.

## Historical research: 2024–2026

The generated fixture is the canonical submission backtest because it can be reproduced without redistributing third-party market data. A separate historical investigation used actual BTC and ETH perpetual candle and funding data from the [dYdX Chain indexer](https://docs.dydx.exchange/concepts-architecture/indexer).

### Historical sources and period

- [Federal Reserve monetary policy releases](https://www.federalreserve.gov/monetarypolicy/fomccalendars.htm)
- [BLS CPI archive](https://www.bls.gov/bls/news-release/cpi.htm), [employment archive](https://www.bls.gov/bls/news-release/empsit.htm) and [PPI archive](https://www.bls.gov/bls/news-release/ppi.htm)
- [Event calendar](events-v2.json) and [publication-time provenance](events-v2-provenance.json), including individual official source URLs and UTC conversion.
- [BTC data manifest](research/historical-BTC-USD_manifest.json), [ETH data manifest](research/historical-ETH-USD_manifest.json) and [minute data manifest](research/historical-minute-manifest.json), with retrieval URLs, date ranges and SHA-256 fingerprints.

The historical study used 129 scheduled announcements over 2024–2026, 126 matched non-event controls, and three political examples excluded from the scheduled sample. Hourly market data requests cover December 24, 2023 (warm-up) to December 30, 2026 UTC. The minute manifest records 234 requested execution windows. Raw provider response bodies are not committed.

### Research methodology

Training: 2024. Validation: 2025. Retrospective holdout: 2026; earlier short-horizon experiments were already known, so this is not a pristine holdout.

The frozen historical protocol evaluated four observation windows (1, 2, 4 and 24 hours), six holding windows (1, 2, 4, 24, 168 and 720 hours), and five directional rules (continuation, reversal, long-only continuation, short-only continuation and trend-aligned continuation). This yielded 120 strategy hypotheses and 1,008 training/validation summaries including comparator and cost combinations.

The selected rule was a one-hour observation, short-only continuation and a 24-hour holding period. Its execution was subsequently tested with observed minute bars at +1 and +2 minutes, without refitting the signal after the 2026 result. See [research/PROTOCOL.md](research/PROTOCOL.md), [research/frozen-v3-selection.json](research/frozen-v3-selection.json) and [research/EXECUTION-SENSITIVITY.md](research/EXECUTION-SENSITIVITY.md).

### Historical result

Net cash change on separately initialized 10,000 USD annual accounts:

| Year | Close-price research estimate | Native hourly engine | Native +1 min engine | +1 min, doubled commission |
| --- | ---: | ---: | ---: | ---: |
| 2024 | +49.89 | −3.93 | +42.53 | +26.50 |
| 2025 | +54.65 | −5.51 | +34.72 | +23.20 |
| 2026 | +66.71 | +1.37 | −0.34 | −13.22 |

The close-price model does not use the engine's adverse half-wick execution price. The +2 minute sensitivity returned +4.86 USD in 2026 at base friction and −2.62 USD at doubled commission. Only 12 of 17 idealized 2026 entries survived the +1 minute gate; seven survived +2 minutes. ETH replication lost in 2026, and unconditional short exposure outperformed the close-price candidate during that year.

**The historical investigation has not established a dependable profitable edge.** Small samples, execution-price sensitivity, missing minute observations, funding assumptions and the retrospective nature of the holdout limit the conclusion.

### Reproducing the historical work

Follow [research/README.md](research/README.md) for the exact acquisition, checksum verification, study, native BYTEX historical replay and independent execution/settlement verification commands. Python NumPy is required for the historical study, in addition to the fixture prerequisites. Public dYdX indexer data was accessed without an API key in the original investigation; availability and data-use terms may change. The original manifests identify each requested range and file fingerprint. If data differs or becomes unavailable, do not present the new result as identical.

## Repository structure

| Path | Purpose |
| --- | --- |
| [Strategy/NewsitV3.cs](Strategy/NewsitV3.cs) | Reaction calculation, plugin and hourly research strategy |
| [Strategy/MinuteExecution.cs](Strategy/MinuteExecution.cs) | Submitted minute-execution strategy |
| [Strategy/NewsitV3.csproj](Strategy/NewsitV3.csproj) | C# project referencing the BYTEX public API |
| [backtest.json](backtest.json) | Runnable submitted engine configuration |
| [result.json](result.json) | Original BYTEX JSON backtest result |
| [instrument.json](instrument.json) | Simulated BTC perpetual instrument |
| [Checks/](Checks/) | Signal and timing verification |
| [FundingImport/](FundingImport/) | Funding-event import into the BYTEX catalog |
| [scripts/](scripts/) | Deterministic fixture generation and reproducible runner |
| [evidence/](evidence/) | Input fingerprints and recorded verification |
| [research/](research/) | Historical protocol, acquisition, manifests, replay and checks |

## License

[Apache License 2.0](LICENSE).
