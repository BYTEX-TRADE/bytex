# ORACLE Phase 1 — Repository and Security Audit

**Status:** Phase 1 inspection complete; Phase 2 was subsequently approved and implementation is underway.  
**Audit date:** 2026-12-23  
**Repository state inspected:** `main`, commit `0cc833d`  
**Scope:** Read-only inspection of repository documentation, source, examples, tests, dependency manifests, and repository-local GitHub configuration. This report is the only requested file created for the audit.

## 1. Prior-audit check and audit method

No prior completed ORACLE Phase 1 audit or saved report was found in the accessible session history, repository files, or session artifact directory. The repository had no ORACLE implementation or audit document before this report. The only `Oracle` source match found was Hyperliquid's `oraclePx` market-data field, unrelated to a named ORACLE strategy.

This audit read the files cited below and searched the source for relevant interfaces, order/risk types, and certificate-validation patterns. It did **not** restore dependencies, execute project code, run tests/builds/scanners, inspect live GitHub repository settings, or review every adapter implementation. Findings are consequently limited to the inspected material. In particular, the absence of a match in a repository search is not proof that no issue exists anywhere in the codebase.

## 2. Repository architecture

The solution is a .NET 10 event-driven trading engine (`Bytex.slnx`, `global.json`, `Directory.Build.props`). The source dependency structure and intended roles are:

| Area | Projects and responsibility |
|---|---|
| Core | `src/Bytex.Core`: trading domain and identifiers, messaging, clock, cache, portfolio, Strategy SDK, order policy, adapter/plugin contracts, and runtime/coordination engines. |
| Strategy data and simulation | `src/Bytex.Indicators` supplies indicators; `src/Bytex.Data` supplies Parquet archives, CSV loading and catalog abstractions; `src/Bytex.Backtest` supplies deterministic event replay, simulated venues and results/reports. |
| Live execution | `src/Bytex.Live` supplies trading nodes, network infrastructure, live/sandbox runtime and local control. |
| Extension projects | `src/Bytex.Adapters.*` contains venue/data-provider adapters; `src/Bytex.Persistence.*` contains PostgreSQL, Redis and S3-compatible persistence/storage integrations. |
| User interfaces and examples | `src/Bytex.Cli` is the CLI; `src/Bytex.Documents` implements validated graph-based strategies; `examples/` contains C# examples, documents and run configurations. |
| Verification | `tests/` contains eight test projects; `bench/Bytex.Benchmarks` contains benchmark code. |

The runtime is event-driven and single-threaded for strategy handlers. Backtest, sandbox and live nodes share the strategy interfaces; the venue simulator and real adapters supply different execution behavior. Public APIs are versioned/snapshotted (`api/` and `docs/versioning.md`).

## 3. Actual strategy implementation interface

The concrete extension point is `Bytex.Core.Trading.Strategy<TConfig>` in `src/Bytex.Core/Trading/Strategy.cs`, deriving from `Strategy`, which derives from `RuntimeModule` (`src/Bytex.Core/Trading/RuntimeModule.cs`). A typed strategy config derives from `StrategyConfig` (itself a `RuntimeModuleConfig`).

An implementation normally:

1. Defines a config record with required `MarketKey`/data-series fields and strategy parameters.
2. Constructs indicators in its strategy constructor.
3. Overrides `OnStart()` to resolve/cache instruments, register indicators and subscribe to data.
4. Handles data in hooks such as `OnBar(Bar)`, `OnQuoteTick`, `OnTradeTick` or order-book hooks. Registered indicators are updated before the corresponding handler runs.
5. Uses the protected `OrderFactory` and trading helpers to submit/manage orders. Execution results arrive asynchronously through order/position hooks and events; `SubmitOrder` does not synchronously fill.
6. May implement `OnStop()` cleanup and `OnSave()`/`OnLoad()` for persisted strategy state.

`Strategy` provides hooks for individual order lifecycle events (including fill/deny/reject/cancel/trigger/update) and position opened/changed/closed events, plus general event hooks. Trading helpers include `SubmitOrder`, `SubmitOrderList`, `ModifyOrder`, cancellation helpers, `ClosePosition`, and `CloseAllPositions`. `RuntimeModule` adds lifecycle, market-data subscriptions/requests, timers, indicator registration, cache/portfolio access, and background-work/posting facilities. Handler execution is serialized on the runtime thread; blocking work is discouraged.

The concrete example is `Bytex.Examples.Strategies.EmaCross` in `examples/Bytex.Examples/Strategies/EmaCross.cs`. Its `EmaCrossConfig : StrategyConfig` requires a market and candle series; it registers two EMAs in `OnStart`, subscribes to bars, submits a market buy when fast EMA exceeds slow EMA while flat, closes a long when fast EMA falls below slow EMA, and cancels/closes on stop. `examples/Bytex.Examples/ExamplesPlugin.cs` exposes the assembly for plugin loading. This is an appropriate pattern for a bespoke ORACLE strategy if its rules are supplied.

## 4. Existing indicators and order types

### Indicators

`src/Bytex.Indicators/` includes the following built-in indicator classes (also catalogued in `docs/concepts/indicators.md`):

- Moving averages: `SimpleMovingAverage`, `ExponentialMovingAverage`, `WeightedMovingAverage`, `DoubleExponentialMovingAverage`, `HullMovingAverage`, `VolumeWeightedAveragePrice`.
- Oscillators/volume: `RelativeStrengthIndex`, `MovingAverageConvergenceDivergence`, `RateOfChange`, `Stochastics`, `OnBalanceVolume`, `CommodityChannelIndex`, `MoneyFlowIndex`, `ChandeMomentumOscillator`.
- Volatility/trend: `AverageTrueRange`, `BollingerBands`, `KeltnerChannel`, `DonchianChannel`, `AverageDirectionalIndex`, `AroonOscillator`, `LinearRegression`, `Supertrend`, `ParabolicSar`, `Ichimoku`.
- Book data: `BookImbalance` (`IOrderBookIndicator`).

Indicators expose initialization/input state and reset semantics; registration connects them to a selected stream. `BookImbalance` needs order-book data and is not a document indicator. Some bar indicators need OHLC or volume; input-type constraints are documented. Tests include shared contract/warm-up/reset checks and per-indicator reference tests (`tests/Bytex.Indicators.Tests/`).

### Orders

The concrete order classes and enum values in `src/Bytex.Core/Model/Orders/OrderTypes.cs` and `src/Bytex.Core/Model/Enums.cs` are:

- `MarketOrder`, `LimitOrder`, `StopMarketOrder`, `StopLimitOrder`
- `MarketIfTouchedOrder`, `LimitIfTouchedOrder`
- `TrailingStopMarketOrder`, `TrailingStopLimitOrder`
- `MarketToLimitOrder`

`OrderFactory` (`src/Bytex.Core/Trading/OrderFactory.cs`) creates these, plus `BracketOrder` and grouped order lists. Orders support `Gtc`, `Ioc`, `Fok`, `Gtd`, `Day`, `AtTheOpen` and `AtTheClose` time-in-force values, subject to order-type/venue support. Shared options include post-only, reduce-only, quote-quantity, iceberg display size, trigger source/emulation, linked contingencies (OCO/OTO/OUO), and execution scheduling (including shipped TWAP). Details and simulator limitations are in `docs/concepts/orders.md` and `docs/concepts/backtesting.md`.

## 5. Risk-management capabilities

`OrderPolicy` (`src/Bytex.Core/Engines/OrderPolicy.cs`) is the shared pre-trade gate: trading commands pass through it before execution. `OrderPolicyConfig` checks include instrument/quantity/price validity, per-order notional limits, available cash and margin, and submit/modify rates. Cash and margin checks default on; `Bypass` exists and skips checks, so it must not be enabled casually in a production configuration.

`RiskLimits` supports:

- Period loss limits in a fixed currency or percentage of equity, counting realised and open P&L, with open loss watched as prices arrive.
- Loss-limit responses: deny adds, halt new risk/reduce-only mode, or explicitly configured flattening.
- Drawdown limits from day, since-start, or since-high baselines.
- Maximum exposure; per-instrument base-quantity ceilings (`MaxPositionBase`); open-position caps; and working-order caps, per instrument and account-wide.
- Live limit replacement and trading-state controls (`Active`, `Reducing`, `Halted`). Reducing orders are generally allowed through limits.

Limits are opt-in unless specifically noted above. Tests exist for risk limits, drawdown, order caps, margin/cash, rate limiting, trading-state transitions, and watching open loss (`tests/Bytex.Core.Tests/Engines/`). The detailed operational semantics are in `docs/concepts/risk.md`.

## 6. Backtesting workflow and exact commands

There are two primary workflows (`docs/concepts/backtesting.md`):

1. **In-memory `BacktestEngine`:** construct/add instruments, simulated venue(s), market data and strategy; call `Run()` and inspect `GetResult()`. `tests/Bytex.Backtest.Tests/BacktestEngineTests.cs` verifies a run without data or a venue is rejected.
2. **Catalog/config `BacktestNode` and CLI:** load market data from a catalog and a run config; strategies are loaded through plugin providers; outputs are written to the configured report directory. Batch and parameter search workflows are also supported.

### Self-contained deterministic example

Documented repository command:

```bash
dotnet run --project examples/Bytex.Examples -- backtest-ema-cross
```

It generates a synthetic BTC/USDT spot instrument and minute bars internally; there is no external market-data file, venue account or credential required. `examples/Bytex.Examples/Program.cs` defaults to 5,000 bars and accepts an optional count after the command name. `TestData.RandomWalkBars` uses a fixed random seed (7) and a fixed default start time (`examples/Bytex.Examples/TestData.cs`). This demonstrates wiring/replay only; synthetic data is not evidence of strategy performance on historical markets.

To generate a catalog for the CLI example:

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

### CLI catalog/config run

The CLI guide's documented invocation is:

```bash
bytex --plugins ./plugins backtest --config backtest-ema-cross.json
```

This invocation assumes the `bytex` CLI is installed/available and a plugin directory containing the strategy assembly and dependencies. The example config is `examples/configs/backtest-ema-cross.json`; its required matching inputs include a catalog at `./catalog` containing instrument metadata and bars for `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, a `SIM` venue with account type and starting balances, and a strategy provider/name/payload. The strategy payload names `bx-market:v2/SIM/BTCUSDT`, the same candle series, EMA periods, and trade size. Market/candle-series identities must match the catalog and run configuration.

The full CLI guide also documents CSV import and data-catalog commands (`docs/getting-started/cli.md`). Backtest result outputs include summary statistics and reports; the simulator exposes configurable fee/fill/latency/bar execution, liquidity, funding, margin and liquidation models. Its known limitations include bar-path assumptions, bounded bar-volume fills, simplified liquidation/market impact, and queue/fill modeling assumptions; see `docs/concepts/backtesting.md#known-limitations`.

No backtest command, build or test was run during this audit, as requested. The applicable documented commands and CI commands are not validation results.

## 7. Tests and verification inventory

There are eight test projects: `Bytex.Core.Tests`, `Bytex.Indicators.Tests`, `Bytex.Data.Tests`, `Bytex.Backtest.Tests`, `Bytex.Live.Tests`, `Bytex.Adapters.Tests`, `Bytex.Cli.Tests`, and `Bytex.Documents.Tests`. Relevant inspected coverage includes:

- `tests/Bytex.Core.Tests/Trading/StrategyTests.cs` and `tests/Bytex.Core.Tests/Engines/OrderPolicyLimitsTests.cs`
- `tests/Bytex.Indicators.Tests/IndicatorContractTests.cs`
- `tests/Bytex.Backtest.Tests/BacktestEngineTests.cs`, with related order matching, determinism, reports and risk tests in the same project.

`tests/README.md` documents `dotnet test`, project-specific tests and name-filtered tests and says the normal suite is offline/deterministic. Its test-project table currently omits `Bytex.Documents.Tests`, although that project exists in the checkout; consider correcting that inventory if documentation cleanup is in scope. CI runs restore, Release build and all tests on Ubuntu, Windows and macOS. No test results are claimed here.

## 8. Dependencies and GitHub Actions

### Dependencies

- `Directory.Build.props` sets `net10.0`, nullable/implicit usings, deterministic builds, latest language/analyzer settings, and package metadata at version 1.0.1. `global.json` requests SDK 10.0.100 with latest-feature roll-forward.
- `Directory.Packages.props` centralizes package versions and enables central transitive pinning. Declared package families include Microsoft.Extensions configuration/DI/hosting/logging, `Npgsql` 10.0.3, `Parquet.Net` 6.1.0, `StackExchange.Redis` 3.1.31, `System.CommandLine` 2.0.11, `Microsoft.NET.Test.Sdk` 17.14.1, xUnit 2.9.3, its test runner 3.1.3, coverlet 6.0.4 and BenchmarkDotNet 0.15.2.
- Project files place runtime dependencies in the CLI, persistence, data/live/core and benchmark projects; most venue adapter projects depend on in-repository Core/Live projects rather than declaring extra NuGet packages.
- No `packages.lock.json` or NuGet.Config was found in the checkout. This report did not resolve transitive dependencies or check current advisory status; pinned direct versions alone do not establish that the dependency graph has no known vulnerabilities.

### Workflows and repository-local security automation

- `.github/workflows/ci.yml` triggers on pushes to `main`/`hackathon`, PRs to `main`, and manual dispatch. It uses a three-OS build/test matrix, validates community documents, runs a separate hackathon macOS quick start/live-public-data check under an environment gate, and packs/verifies packages. Workflow token permissions are `contents: read`.
- `.github/workflows/release.yml` handles version tags, builds/tests/packs and verifies packages before publishing. The publish job has narrowly scoped `contents: write` and `id-token: write`; checkout disables persisted credentials, package publishing uses NuGet Trusted Publishing, the release commit is checked against `main` and the tag, and the tested artifact and checksums are reused/verified. The local package-verification action also checks package metadata, source revision, archive integrity and changelog notes.
- Workflow actions are referenced by version tags (for example `actions/checkout@v4`), not immutable commit SHAs. Pinning third-party actions to reviewed SHAs, with a controlled update process, would improve supply-chain reproducibility.
- No repository-local Dependabot or CodeQL workflow/configuration was found in the inspected `.github` tree. GitHub-hosted security settings, secret-scanning configuration, branch protections and alert status are outside this checkout and were not inspected.

## 9. Security findings and unresolved concerns

### Findings from the inspected scope

- `SECURITY.md` instructs private vulnerability reporting and explicitly identifies credential leakage and TLS validation as in-scope. It also explicitly warns that arbitrary C# strategies run in-process and are **not sandboxed**.
- The docs direct users to provide exchange credentials through environment/configuration and warn against logging them. Adapter code uses centralized secret accessors; key-related adapter metadata marks secret fields. The inspected material supports these as documented controls, not a proof that every credential path is leak-free.
- No `DangerousAcceptAnyServerCertificateValidator` or equivalent bypass pattern was found by the source search. Ordinary adapter HTTP clients use standard .NET handlers. `src/Bytex.Data/VaultArchiveStore.cs` has a specialized certificate SHA-256 pin check, rejects redirects/proxies, and compares the peer certificate fingerprint; this is a distinct pinning design, not disabled validation. A full TLS review of every transport and configuration path was not performed.
- The release workflow has positive controls described above, but tag-based third-party action references remain a supply-chain hardening opportunity.

### Unresolved security questions / limitations

- There is no confirmed exploitable vulnerability in this limited audit, but no comprehensive source-level threat review, dynamic test, dependency advisory scan, or live GitHub security-settings review was performed.
- Because plugins/strategies are arbitrary in-process code, only load trusted assemblies. If ORACLE code or strategy configs will be supplied by untrusted parties, a separate process/container isolation and permissions design is required; the Strategy SDK itself does not provide a sandbox.
- Verify API-key scopes, withdrawal permission, IP restrictions, venue/account mode, and live execution controls independently before any live trading. The repository notes venue adapters remain beta and authenticated order submission/amend/cancel are not covered by its public-data verification.
- Decide whether to add dependency/security automation and lock files, and whether to pin actions to immutable revisions, as part of the project’s maintenance policy. No changes are made by this report.

## 10. Recommended ORACLE architecture

The lowest-risk fit, **if ORACLE is a bespoke C# signal/trading strategy**, is to implement it as a typed `Strategy<OracleConfig>` using the existing Strategy SDK and avoid changes to Core, the matching engine or venue adapters. The class should subscribe only to its required data, register built-in indicators where appropriate, submit typed `OrderFactory` orders, and rely on the central `OrderPolicy` for account-level limits. Strategy-specific entry/exit semantics belong in the strategy, while risk ceilings should be explicit in run/node configuration. Preserve deterministic decimal calculations and event-driven behavior. Test through the same public APIs in deterministic backtests.

If ORACLE is a declarative graph representable by existing data/indicator/condition/action/risk nodes, first assess `src/Bytex.Documents` rather than adding a second execution framework. If it is instead a reusable framework, adapter, standalone service, or external/ML signal source, its boundary and isolation needs are not defined; do not assume the C# example architecture is appropriate until clarified.

## 11. Likely implementation files identified during the audit

For a first-party C# example strategy using the current layout:

**Likely new files**

- `examples/Bytex.Examples/Strategies/Oracle.cs` — `OracleConfig` and strategy implementation, or separate config/strategy files if project conventions warrant it.
- `tests/Bytex.Backtest.Tests/OracleStrategyTests.cs` — focused deterministic behavior/risk-boundary tests.
- `examples/configs/backtest-oracle.json` — only if the strategy is to be runnable through the catalog/plugin CLI.
- A new `docs/design/` note only if implementation changes a public contract or architectural boundary, per `CONTRIBUTING.md`.

**Potential existing files to update**

- `examples/Bytex.Examples/Program.cs` if ORACLE is exposed as a built-in runnable example.
- `examples/Bytex.Examples/Strategies/` only for strategy-related code; use existing `ExamplesPlugin.cs` discovery behavior unless code inspection during implementation shows a registration change is necessary.
- Relevant tests/docs and `api/` snapshots if public API changes. A strategy confined to the examples project should not need changes to Core or public API snapshots.
- `Directory.Packages.props` and `THIRD-PARTY-NOTICES.md` only if a new dependency is justified; no extra dependency is currently indicated.

This list depends on ORACLE’s intended delivery target. It is not authorization to create these files or begin Phase 2.

## 12. Blockers and missing information at audit time

No ORACLE requirements, design, accepted rules, target market, or implementation artifacts were found. Before implementation, the owner must specify at least:

- Whether ORACLE is a strategy, strategy-document graph, reusable SDK feature, service, or something else.
- Exact signals/indicator parameters, decision timing, instrument(s), venue, candle/data source, timeframe and price basis.
- Entry, exit, stop/target, position-sizing, pyramiding/shorting, order type and time-in-force rules.
- Risk ceilings, currency/account model, drawdown/loss response, and whether it is for backtest, sandbox, live, or multiple environments.
- Required output/reporting, config/plugin integration, data provenance and acceptance criteria.
- Whether any plugin/input is untrusted and, if so, the deployment isolation boundary.

These were the blockers when the read-only audit was completed. The subsequent ORACLE engineering brief supplied requirements and explicitly approved Phase 1 and Phase 2; it supersedes this section's hold on implementation.

## 13. Post-audit approval update

The user later provided a detailed implementation brief, approved the audit, and authorized Phase 2. ORACLE implementation is therefore underway in the examples project, with focused backtest tests and usage documentation. This update changes the project status only; it does not broaden the original audit evidence or convert its bounded security review into a comprehensive security assessment.

Implementation files created or updated so far:

- `examples/Bytex.Examples/Oracle/OracleModels.cs`
- `examples/Bytex.Examples/Oracle/OracleIntelligence.cs`
- `examples/Bytex.Examples/Oracle/OracleRiskManager.cs`
- `examples/Bytex.Examples/Oracle/OracleStrategy.cs`
- `examples/Bytex.Examples/Program.cs`
- `tests/Bytex.Backtest.Tests/OracleStrategyTests.cs`
- `tests/Bytex.Backtest.Tests/Bytex.Backtest.Tests.csproj`
- `docs/concepts/oracle.md` and `docs/concepts/README.md`
- This audit report's status update

The implementation remains in the examples/tests/docs scope; no Core, adapter, dependency-manifest, or benchmark project files have been changed.
