# Newsit

**A reproducible, paper-only news-response strategy for the BYTEX Community track.**

A public economic release can move BTC sharply, but the first move doesn't always continue. Newsit tests whether a measured downside response persists long enough to open a small, delayed simulated short. It can abstain when the data, signal or available volume is inadequate. It does not predict private announcements or interpret sentiment, and it has no live trading, private key, wallet or news subscription.

This is the one-hour signal / one-minute execution candidate from the longer-horizon Newsit research. **A dependable profitable edge has not been established.** The main submitted backtest is deliberately synthetic so any reviewer can reproduce the decision and execution branches without an external market-data license. The separate historical study included real BTC/ETH perpetual candles and funding; it does not establish live profitability.

## Reproduce the community entry

Prerequisites: Git, Python 3.10+ (standard library for the fixture), .NET SDK 10.0.405 or compatible .NET 10 SDK. Network may be needed for the first NuGet dependency restore. Use the BYTEX checkout at commit **0cc833dadc17d5e616a2109f1c7f184541184ab8**.

From the **BYTEX repository root**, with this directory at `examples/community/agozie180-newsit/`:

```sh
python3 examples/community/agozie180-newsit/scripts/judge.py all
```

Windows PowerShell: `py -3 examples/community/agozie180-newsit/scripts/judge.py all`.

The command builds the unmodified engine CLI, builds and runs the 14 C# signal checks, creates the deterministic synthetic dataset, imports hourly bars, minute bars and synthetic funding-rate events into a BYTEX catalog, builds/loads the strategy plugin and runs the engine **twice**. It verifies each expected decision, exact simulated market fill and participation cap, funding timestamps and flat positions, and compares both economic output payloads to the checked-in `result.json`. Wall-clock run timestamps and duration may differ.

The individual steps can also be run separately:

```sh
P=examples/community/agozie180-newsit
python3 "$P/scripts/judge.py" build
python3 "$P/scripts/judge.py" prepare
python3 "$P/scripts/judge.py" run
```

The actual backtest call is:

```sh
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll \
  --plugins .newsit-community/plugins backtest \
  --config examples/community/agozie180-newsit/backtest.json \
  --output .newsit-community/reports
```

Open `.newsit-community/reports/newsit-synthetic-fixture/result.json`, `fills.csv`, `positions.csv`, `funding.csv`, or `tearsheet.html`. The raw decision log is `.newsit-community/logs/backtest-reports.log`. The fixture uses **formula-generated prices only**: 529 hourly bars, 11 sparse minute bars and 528 synthetic funding-rate observations. No historical actual market or news claim. Generator, parameters and input SHA-256 fingerprints are in `scripts/fixture.py` and `evidence/fixture-input.json`; seed 42 controls the deterministic BYTEX fill model.

### Canonical fixture result

Actual engine run on the generated fixture: **3 closed positions (two wins, one loss), 6 fills, 72 funding receipts, USD 10,004.61 ending balance**, USD 3.35 modeled commissions and USD 24.74 maximum marked drawdown. Initial balance USD 10,000; all positions flat. Engine account cash change is +USD 4.61; the engine's realized-position accounting may differ by a cent. These are synthetic test receipts only.

The seven deliberately constructed cases exercise a negative response, overlapping release, positive response veto, insufficient minute liquidity, missing exact entry, delayed exit and adverse-price outcome. This is implementation evidence, not a profitability claim. Historical results are kept separate.

## Strategy and execution

- **Market and risk:** simulated linear BTC-USD perpetual in USD, one position at a time, fixed 750 USD target notional sized from the known decision close, rounded down to 0.001 BTC, 10,000 USD initial balance, 1x modeled collateral and no pyramiding. No actual funds; strategy startup refuses a live clock.
- **Information clock:** each event has a UTC publication timestamp. We wait until one full hour after its next UTC hourly boundary. Anchor is the latest completed hourly close at or before the release. Non-hour releases include a pre-release partial hour in the measured impulse, so the model does not identify a pure causal news effect.
- **Signal:** compute log return from anchor to decision; standardize it by the sample standard deviation of the preceding 24 hourly log returns times sqrt(observed hours). Require a negative standardized move of at least 0.5 in magnitude. Require the preceding 168-hour contiguous price history through decision. No future candles, no order before release, no long in the selected rule.
- **Entry:** one hour after the decision, then exactly one minute later (two-minute mode is the declared latency stress). Enter only on an actually observed minute bar with enough volume under 10% participation ceiling; no missing bar imputation, no favorable retiming. A later overlapping release cannot authorize a second position.
- **Exit:** fixed intended 24h holding from actual entry. A genuinely observed and sufficiently liquid exit minute may delay closure by at most 15 minutes; unresolved exposure is a failed run, not assumed closed. No stop-loss price guarantee.
- **Fill model:** native unmodified BYTEX close-only market fill uses the adverse half-candle wick on the execution bar (sell=(close+low)/2, buy=(close+high)/2). Modeled friction 7.5bps per fill, 15bps stress in historical investigation; no claim of executable historical order-book prices, actual fee tier or spreads.
- **Funding:** the importer writes timestamped rate events into the original BYTEX catalog. Actual historical estimates independently value funding at recorded oracle settlement prices; engine uses most recent market mark and cent rounding. Neither is a guaranteed live account result.

## Historical investigation (not the canonical fixture)

The private historical evidence used 129 scheduled Fed/BLS releases 2024–26, 126 matched controls and three selected political examples excluded from the scheduled sample. 120 research hypotheses + comparator and cost combinations produced 1,008 train/validation summaries; only the one fixed rule above was selected. 2026 is a **retrospective horizon-shift holdout**, not unseen live deployment or a guarantee. The original shorter-horizon experiments were already known before this research.

Summary of the fixed candidate's original locally verified findings (cash change in USD on separately reset 10k accounts):

| Year | Close-price research (not actual engine fills) | Native hourly BYTEX | Native +1 minute BYTEX | +1 minute, doubled cost |
|:--|--:|--:|--:|--:|
| 2024 | +49.89 | -3.93 | +42.53 | +26.50 |
| 2025 | +54.65 | -5.51 | +34.72 | +23.20 |
| 2026 | +66.71 | +1.37 | -0.34 | -13.22 |

Native +2 minute 2026: +4.86 at modeled base friction, -2.62 at doubled friction. Only 12/17 idealized 2026 entries survived the one-minute execution gate; two-minute had seven. ETH fixed-rule replication lost in 2026. Unconditional short exposure outperformed the close-price candidate in 2026. The wider uncertainty and execution dependence do not support a dependable news-specific trading edge. No selective re-tuning or stablecoin strategy is included.

See `research/README.md` for optional source retrieval, input fingerprint verification, independent economic study, 18 original BYTEX historical configurations and their repeat checks. The historical files are **not** the input to committed `backtest.json`. Raw third-party market data and provider response bodies are not redistributed, and data access/rights must be independently reviewed.

## Scope and provenance

C# original strategy and test code, generated fixture, official event timing calendar, deterministic research harness and public source references. The canonical result is actual BYTEX simulator output over the generated fixture. No upstream engine code was changed. AI assistance was used during implementation and research; independently rerun/review the example before submitting or relying on the results. No funding guarantee, prediction of privileged news, or contest acceptance claim.

For a standalone Newsit checkout, clone the upstream engine at the commit above, copy this complete directory into the exact community path, then run the same command from the BYTEX repository root. See `STANDALONE.md`.
