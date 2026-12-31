# Funding-Carry Crowding Exhaustion (`carry-funding-nodes`)

Binance perpetual futures pay or charge funding at 8-hour UTC intervals (`00:00`, `08:00`, `16:00`). Leveraged traders crowd one side as the funding rate spikes past its 30-day distribution and price pushes into a short-term extreme. This strategy waits for two events in order: a funding print beyond 1.5 standard deviations that covers a preset share of taker fees, followed by a 1-hour close outside the prior 8-hour range. Fading the crowded side lets the position collect 8-hour funding carry while holding a hard price stop at the opposite edge of that 8-hour range.

## Architecture: v2 Document Plus Two Stateful Plugin Nodes

The strategy splits declarative execution from stateful math. Built-in v2 nodes (`data.bars`, `data.price`, `data.funding`, `level.range`, `cond.compare`, `cond.all`, `act.order`, `risk.exit`) handle market feeds, range stops, risk sizing, phase transitions, and exit brackets inside `strategy.json`. Two custom nodes in `nodes/Bytex.Community.CarryNodes` (`CarryNodesPlugin`, prefix `carry`, declared in `strategy.json` under `requires`) handle two behaviors that stateless built-in nodes cannot express:

1. **`carry.fundingZScore` (`FundingZScoreNode`, `IStatefulNode`):** Keeps an edge from `data.funding:rate` so `EvaluationPlan.NeedsFunding` subscribes the funding stream, then reads canonical raw decimal fractions from `ICache.FundingRate`. Deduplicating updates by `FundingRateUpdate.EventTime` inserts each 8-hour settlement into the 90-settlement queue once across 1-hour bar closes instead of eight times. The node computes an exact fixed-point decimal z-score (Newton-Raphson square root, zero `double` state), applies a `minStdDev` floor (`0.00003`) to prevent division blowups during flat regimes, enforces carry-sign hurdles anchored to Binance's `+1.00 bp` baseline (`minShortFunding = +0.00008`, `minLongFunding = -0.00002`), and checks `carryToFeeRatio = abs(rate) * expectedHoldSettlements / roundTripFee`.
2. **`carry.equityDrawdownGuard` (`EquityDrawdownGuardNode`, `IStatefulNode`, `IPositionEventObserver`):** Reads settled account balance (including funding credits and debits) plus open unrealized PnL to track true mark-to-market equity and its high-water mark across UTC midnight and restarts. After any losing `PositionClosed` event, the node counts down `cooldownBarsAfterLoss` (`12`) on unique `IsBarClose` timestamps rather than session bar indices. If mark-to-market drawdown hits `maxDrawdownPct`, the node cancels open orders, flattens open positions, emits a `ddHalt` decision, and persists `halted = true` across `SaveState` / `LoadState`.

Both `Bytex.Core` and `Bytex.Documents` references in `Bytex.Community.CarryNodes.csproj` set `Private="false"` and `ExcludeAssets="runtime"` so the plugin loads into the host CLI without duplicating engine assemblies.

## Market, Dataset, and Empirical Funding Distribution

- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT-PERP` (`CryptoPerpetual`, quote/settlement `USDT`, tick `0.10`, lot `0.001`, maker `0.02%`, taker `0.05%`, initial margin `5%`, maintenance margin `0.5%`, max leverage `20x`).
- **Timeframe and streams:** 1-hour provider bars (`bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/1/last/provider`) paired with 8-hour funding updates.
- **Window:** 24 full months from `2024-07-01T00:00:00Z` to `2026-06-30T23:59:59Z` (`17,520` 1h bars and `2,190` 8h funding prints).
- **Source and integrity:** 48 public Binance Vision ZIP archives from `https://data.binance.vision/data/futures/um/monthly/` (`klines/BTCUSDT/1h/` and `fundingRate/BTCUSDT/`), pinned by SHA-256 in `checksums.sha256`. `tools/BuildCatalog` verifies all 48 ZIPs against `checksums.sha256` before writing the `MarketArchive` to `./carry-funding-data` and asserting zero `MarketArchive.Check()` problems.
- **Zero-look-ahead timestamp alignment:** Binance Vision `fundingRate` CSVs exhibit `+3` to `+15 ms` drift on `calc_time` past exact UTC settlement hours (`884` of `2,190` rows). Leaving raw millisecond drift in the archive dispatches the `08:00:00.000` bar before the `08:00:00.004` funding event, which would credit instantaneous settlement funding to a position opened on that bar. `BuildCatalog` snaps `calc_time` values within `+-60 s` to the exact UTC hour, and `backtest.json` loads funding before bars so settlement clears before bar-close entry evaluation. `CarryNodesTests.A_position_opened_at_the_settlement_bar_does_not_collect_that_settlements_funding` locks this invariant.

Raw 24-month Binance UM `BTCUSDT` funding distribution (`n = 2,190` 8h prints, in basis points):

| Slice | Count | Min | p05 | p10 | p25 | p50 | p75 | p90 | p95 | Max | Mean | StdDev | Prints `>= +1.5 bp` |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Full 24m (`2024-07` to `2026-06`) | 2,190 | -1.52 | -0.46 | -0.24 | +0.10 | +0.43 | +0.88 | +1.00 | +1.00 | +7.24 | +0.45 | 0.59 | 41 (1.9%) |
| In-sample (`2024-07` to `2025-06`) | 1,095 | -1.52 | - | - | - | - | - | - | - | +7.24 | +0.57 | 0.66 | 41 (3.7%) |
| Out-of-sample (`2025-07` to `2026-06`) | 1,095 | - | - | - | - | - | - | - | - | +1.00 | +0.32 | 0.48 | 0 (0.0%) |

The out-of-sample year shows sharp basis compression: zero 8-hour funding prints exceeded Binance's `+1.00 bp` interest clamp across `2025-07` through `2026-06`.

## Entry, Exit, Sizing, and Risk Rules

Two phases govern trade lifecycle inside `strategy.json`: `scan` (initial, holds `breakLow`, `breakHigh`, `shortSignal`, `longSignal`) transitions to `inCarry` on `shortOrder:filled` or `longOrder:filled`, then returns to `scan` on `protectShort:closed` or `protectLong:closed` with `repeat.enabled = true`.

- **Short entry (`shortOrder`):** `carryZ:crowdedLong` (`ready`, `zScore >= 1.5`, `rate >= +0.00008` [`+0.8 bp`], `carryToFeeRatio >= 0.20`) AND `price:value < range:low` (8-hour prior low, `excludeCurrent = true`) AND `ddGuard:allowEntry` AND `range:ready`. Market sell (`onlyWhenFlat = true`).
- **Long entry (`longOrder`):** `carryZ:crowdedShort` (`ready`, `zScore <= -1.5`, `rate <= -0.00002` [`-0.2 bp`], `carryToFeeRatio >= 0.05`) AND `price:value > range:high` (8-hour prior high, `excludeCurrent = true`) AND `ddGuard:allowEntry` AND `range:ready`. Market buy (`onlyWhenFlat = true`).
- **Stop, target, trail, and time stop (`protectShort` / `protectLong`):** Stop anchored at `range:high` (shorts) or `range:low` (longs) with `0` tick offset. Because `breakLow` guarantees `close < range:low <= range:high` (and symmetric for longs), the stop starts behind market price on all 64 entries and triggers zero stop rejections under `rejectStopOrdersAtMarket: true`. Take-profit sits at `2R`, trailing moves stop to breakeven after `+1R`, and `timeStopBars = 24` exits stagnant positions after 24 hours.
- **Position sizing:** `riskPercent = 0.4%` of account balance divided by entry-to-stop distance, bounded by `maxNotional = 50,000 USDT`, `maxPercentOfBalance = 50%`, and `2x` margin leverage.
- **Account risk guard:** `maxDrawdownPct = 10%` MTM halt in baseline (`3%` tested in ablation below) plus `cooldownBars = 12` 1-hour bar closes after any losing trade.

| Parameter | Default | Role |
|---|---:|---|
| `fundingWindow` | `90` | Unique 8h settlements in rolling z-score (~30 days) |
| `shortZ` / `longZ` | `1.5` / `1.5` | Z-score magnitude threshold for crowded regimes |
| `minShortFunding` | `0.00008` | Minimum positive raw rate (`+0.8 bp`) for short carry |
| `minLongFunding` | `-0.00002` | Maximum negative raw rate (`-0.2 bp`) for long carry |
| `rangeLookback` | `8` | Prior-bar count (`excludeCurrent: true`) for breakout and stop anchor |
| `riskPercent` | `0.4` | Account balance risk per trade (%) |
| `maxNotional` / `maxPercentOfBalance` | `50000` / `50` | Hard notional (`USDT`) and balance-share (%) ceilings |
| `targetR` / `timeStopBars` | `2` / `24` | Reward multiple (`R`) and max hold duration (hours) |
| `maxDrawdownPct` / `cooldownBars` | `10` / `12` | Persistent MTM halt (%) and post-loss bar cooldown |

## Reproduce the Run

Tested on **BYTEX Engine `1.0.1`** (commit `0cc833d`) with **.NET SDK `10.0.405`** on Arch Linux x86_64. Run these commands from the repository root.

1. Build the custom node plugin:

```sh
dotnet build examples/community/faiz-abdurrachman-carry-funding-nodes/nodes/Bytex.Community.CarryNodes/Bytex.Community.CarryNodes.csproj -c Release
```

2. Download and checksum-verify the 48 Binance Vision archives and build `./carry-funding-data` (pass `--offline` on repeat runs once `./carry-funding-data/raw/` holds the cached ZIPs):

```sh
dotnet run --project examples/community/faiz-abdurrachman-carry-funding-nodes/tools/BuildCatalog -- --output ./carry-funding-data
```

3. Confirm `strategy.json` blocks without the plugin (`BLOCK NODE_PROVIDER_MISSING`) and passes with zero warnings once loaded against the catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/faiz-abdurrachman-carry-funding-nodes/strategy.json

dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/faiz-abdurrachman-carry-funding-nodes/nodes/Bytex.Community.CarryNodes/bin/Release/net10.0 \
  documents validate \
  --document examples/community/faiz-abdurrachman-carry-funding-nodes/strategy.json \
  --catalog ./carry-funding-data
```

4. Run the 24-month backtest (`backtest.json` writes reports to `./carry-funding-reports/carry-funding-nodes-24m/`):

```sh
dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/faiz-abdurrachman-carry-funding-nodes/nodes/Bytex.Community.CarryNodes/bin/Release/net10.0 \
  backtest \
  --config examples/community/faiz-abdurrachman-carry-funding-nodes/backtest.json
```

5. Run the unit and restart-equivalence test suite (`7/7` tests):

```sh
dotnet test examples/community/faiz-abdurrachman-carry-funding-nodes/tests/CarryNodes.Tests/CarryNodes.Tests.csproj
```

6. Verify bit-for-bit determinism across back-to-back runs (stripping wall-clock run fields):

```sh
jq 'del(.runStarted, .runFinished, .elapsedSeconds)' \
  ./carry-funding-reports/carry-funding-nodes-24m/result.json | sha256sum
```

Expected normalized `result.json` SHA-256: `b8caad669461fb568e7bc840fcb48d7248c1c7aa69e4369d9122f484d70a9352`.

Expected CSV SHA-256 hashes under `./carry-funding-reports/carry-funding-nodes-24m/`:

| File | SHA-256 |
|---|---|
| `accounts.csv` | `4fa642b026e0d6d4a9185491d09630d1888bea0ac3faef2f0b3b2ab6a7712922` |
| `equity_USDT.csv` | `195e9a2d3d8b8b0628e3a98a0527107f9189572f2f1f551d46fd7941f961a2b3` |
| `fills.csv` | `4cb99ab7eed8a64994c5cea7f6603d1e74601d24a9341dccee598b17a49261b8` |
| `funding.csv` | `7cad69d6e21c50f672ecf5fa2521c372344892d5fea6be0b5957d05d9614d74f` |
| `orders.csv` | `0eac6756ebfd330762d37cec43e3e12f22c4c697d3d73697047f7d1d9a7b4847` |
| `positions.csv` | `bdfa559ab16120ff0fb0c62e28647bb46b0a7b652b15ddcd8d96cc60b6908174` |

## Baseline Backtest Audit (`result.json`)

Backtest settings: `BINANCE` margin netting venue, `100,000.00 USDT` starting balance, `2x` leverage, `barExecution = ohlcPath`, `rejectStopOrdersAtMarket = true`, `closePositionsAtEnd = true`, VIP-0 taker commission `0.05%` (`0.0005`).

- **Engine throughput:** `19,710` iterations (`17,520` bars + `2,190` funding events) in `2.118s`; `0` faulted strategies.
- **Account summary (`USDT`):** Starting `100,000.00`, ending `99,979.07` (`99,979.07006517`), gross PnL before fees `+1,378.73`, total commissions `1,399.66` (`1,399.65820090`), net PnL `-20.93` (`-0.02%`), max drawdown `3,245.38` (`3.21%`), Sharpe `0.01`, Sortino `0.01`, profit factor `0.99`, expectancy `-1.96`.
- **Trades:** `64` closed (`32` Long, `32` Short, `0` open), `24` winners / `40` losers (`37.5%` win rate), average winner `+468.51 USDT`, average loser `-284.24 USDT`, largest winner `+986.24 USDT`, largest loser `-481.11 USDT`, average hold `17h 12m 11s` (`61,931.25s`).
- **Orders and exits:** `226` total orders (`128` Filled, `98` Canceled, `0` Rejected). Exit breakdown: `33` time-stop market exits, `22` protective stops, `8` 2R targets, `1` end-of-run shutdown close.
- **Dynamic sizing proof:** `riskPercent = 0.4%` determined entry size on `59/64` (`92.2%`) trades (`$8,801` to `$49,885` notional, median `$20,257`). The remaining `5/64` entries hit the `$50,000` notional cap.
- **Funding audit:** `0` entry-bar look-ahead overlaps (`funding Timestamp == position TsOpened`). Across the 24 months, open positions settled `135` funding payments: `93` credits (`+127.63 USDT`) and `42` debits (`-23.34 USDT`), netting `+104.29 USDT`.

## Robustness, Stress Tests, and Drawdown-Guard Ablation

All runs below reuse the same `strategy.json` and `./carry-funding-data` catalog while changing the backtest time window, taker fee multiplier, or `maxDrawdownPct` parameter.

| Experiment | Trades (L / S) | Win Rate | Net PnL (USDT) | Return | Fees (USDT) | Funding Settlements (Net USDT) | Max DD | Sharpe | Profit Factor |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Baseline 24m (`2024-07` to `2026-06`) | 64 (32 / 32) | 37.5% | -20.93 | -0.02% | 1,399.66 | 135 (+104.29) | 3.21% | 0.01 | 0.99 |
| In-sample 12m (`2024-07` to `2025-06`) | 35 (18 / 17) | 42.9% | +473.50 | +0.47% | 721.36 | 72 (+38.26) | 2.71% | 0.15 | 1.07 |
| Out-of-sample 12m (`2025-07` to `2026-06`) | 27 (14 / 13) | 29.6% | -743.18 | -0.74% | 636.12 | 57 (+54.38) | 3.10% | -0.26 | 0.83 |
| Fee stress `1.5x` (`7.5 bps` taker) | 64 (32 / 32) | 37.5% | -717.46 | -0.72% | 2,092.12 | 135 (+103.87) | 3.61% | -0.10 | 0.93 |
| Fee stress `2.0x` (`10.0 bps` taker) | 64 (32 / 32) | 37.5% | -1,419.97 | -1.42% | 2,780.16 | 135 (+103.44) | 4.02% | -0.22 | 0.88 |
| DD-halt ablation (`maxDrawdownPct = 3`) | 58 (29 / 29) | 32.8% | -1,950.04 | -1.95% | 1,307.88 | 119 (+88.10) | 3.08% | -0.32 | 0.82 |

- **In-sample vs. out-of-sample:** The strategy holds positive gross expectancy (`+1,378.73 USDT` pre-fee across 24 months) and positive net carry in both halves (`+38.26 USDT` IS, `+54.38 USDT` OOS). Under `0.05%` VIP-0 taker fees, post-ETF funding compression in the OOS year pushed net performance below breakeven (`-0.74%`). Running this thesis in production requires passive maker entries (`0.02%` or lower fee tier) rather than paying taker spread on market entries and time stops.
- **3% DD-halt verification:** Setting `maxDrawdownPct = 3` exercises the circuit breaker on live data. After consecutive stop-outs on trades #56 and #57, trade #58 (`Short`, opened `2026-05-27T04:00:00Z` at `75,595.40`) crossed `3.08%` MTM drawdown (`3,117.16 USDT`) at `2026-05-27T06:00:00Z`. `ddGuard` flattened the short via market order at `75,692.50` and blocked the final 6 trades of the 24-month dataset.

## Unit Test Coverage (`CarryNodes.Tests`)

`CarryNodes.Tests` passes `7/7` tests covering:
- Plugin manifest enforcement (`NODE_PROVIDER_MISSING` without `CarryNodesPlugin`, zero warnings with plugin).
- `EventTime` deduplication of 8-hour settlements across 1-hour bars, canonical raw `ICache.FundingRate` scaling, `minStdDev` flat-funding protection, and exact z-score math (`z = 3.0` on a `+4.0 bp` spike after nine `+1.0 bp` prints).
- Zero look-ahead funding settlement on the entry bar (`T` credits `0`, `T + 8h` settles positive carry).
- Mid-run `Save()` / `Load()` restart equivalence against an uninterrupted 160-hour run.
- Persistent MTM drawdown circuit breaker across restarts (`halted = true`, `0` new entries after reload).
- Post-loss bar-close cooldown countdown across two consecutive restarts.
- Invariant formatting and JSON state serialization under a hostile comma-decimal culture (`0,5` separator, `~` negative sign).
