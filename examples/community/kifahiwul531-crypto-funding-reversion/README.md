# Perpetual funding-rate extremes reversion

A compiled BYTEX strategy for the Binance USDⓈ-M BTCUSDT perpetual. It asks whether a second push away from fair value is worth fading when holding the crowded side has just become unusually expensive.

The signal uses a **settled** funding rate as a proxy for positioning. A positive shock can qualify a short, a negative shock a long. It takes a local outlier, a material signed rate, an extended price, exhausted momentum and a moderate trend to place an order. The strategy posts one short-lived limit beyond the close. If price has already reverted, it misses the trade.

## 2025 replay

[Engine commit `0cc833d`](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8) · [Configuration](backtest.json) · [Unmodified engine report](result.json)

| Measure | Result |
| --- | ---: |
| Starting → ending balance | 10,000.00000000 → 10,058.85279509 USDT |
| Net P&L / return | +58.85279509 USDT / +0.5885279509% |
| Maximum marked drawdown | 110.52930321 USDT / 1.09916327% |
| Commission paid | 21.39275229 USDT |
| Net funding over 3 settlements | −0.16575262 USDT |
| Orders / fills / closed positions | 47 / 18 / 9 |
| Long / short positions | 3 / 6 |
| Winners / losers | 5 / 4 |
| Open positions / liquidations / strategy faults | 0 / 0 / 0 |

Of 15 brackets, nine filled and six were canceled without an entry. Three positions exited at the EMA, four at the protective stop (including a profitable trailing exit) and two on a change in funding. The book reconciles to **80.41130000 USDT gross trading P&L − 21.39275229 USDT commissions − 0.16575262 USDT net funding paid**. The engine already includes these costs in ending balance.

**Interpretation.** This is one year with nine trades. The largest winner alone earned 59.86893000 USDT, more than the full year's net P&L. It opened and closed within the same hourly candle. Bar fills share that candle's timestamp, so a reported duration of zero does not establish the actual time between trades. The result is a reproducibility check, with too few observations to establish an edge.

## Reproduce from the repository root

Use the .NET 10 SDK selected by `global.json` (tested with 10.0.405). The plugin, tool and xUnit project are standalone projects. Initial restore needs NuGet access or a populated package cache. All 53 tests use synthetic data or local files, a simulated clock and public BYTEX APIs. They need neither downloads nor a catalog.

```sh
set -eu
s=examples/community/kifahiwul531-crypto-funding-reversion
plugins="$s/bin/Release/net10.0"
run=funding-reversion-2025

dotnet build "$s" -c Release
dotnet build "$s/prep" -c Release
dotnet build "$s/tests" -c Release
dotnet test "$s/tests" -c Release --no-build

dotnet run --project "$s/prep" -c Release --no-build -- "$s/.local"
dotnet run --project src/Bytex.Cli -- --plugins "$plugins" backtest --config "$s/backtest.json" --output "$s/.local/run-1"
dotnet run --project src/Bytex.Cli -- --plugins "$plugins" backtest --config "$s/backtest.json" --output "$s/.local/run-2"

a="$s/.local/run-1/$run"
b="$s/.local/run-2/$run"
dotnet run --project "$s/prep" -c Release --no-build -- --compare "$a/result.json" "$b/result.json"
for csv in "$a"/*.csv; do cmp "$csv" "$b/$(basename "$csv")"; done
```

For the community guide's report location, change the CLI output to `--output ./reports`. The resulting file is `./reports/funding-reversion-2025/result.json`. The plugin directory contains only the strategy assembly and its build metadata. The host supplies BYTEX dependencies. The built-in `bytex.importable` provider resolves the full type name in the JSON.

The two CLI runs must have identical orders, fills, positions, accounts, funding and equity CSVs. The engine writes wall-clock measurements from `DateTimeOffset.UtcNow` and `Stopwatch` ([runner](../../../src/Bytex.Backtest/BacktestEngine.cs), [writer](../../../src/Bytex.Backtest/Results.cs)). The read-only comparator excludes exactly the numeric values of the top-level `runStarted`, `runFinished` and `elapsedSeconds` fields. It compares every remaining UTF-8 byte, including numeric precision, simulated timestamps, IDs, array order and whitespace. Compare runs on the same OS because the writer uses native line endings.

The submitted file is a byte-for-byte copy of the first Linux CLI output. Use the replay digest to check your own runs. The raw file digest identifies this particular run.

| SHA-256 scope | Digest |
| --- | --- |
| Submitted `result.json` | `30db588c920a77bd9d249c4394406272a71d1b277c111902c05246f214ed066f` |
| Comparator output on Linux (LF) | `282f9c2e266bd8e1b1c9e6bbab5fab1fb157fe0fcf28e06260d4780feaaf4131` |
| Comparator output on Windows (CRLF) | `1de941c2474a19c827f0d77e8c9413136b3ef7405d8367dfa0f781e0e49e445b` |

## Signal and order lifecycle

1. **Score each settlement once.** For each UTC eight-hour slot, form `z = (rate − mean) / σ` over the preceding 42 rates (14 days). Score before enqueueing the new rate. Use a centered population variance and a decimal Newton square root. No score is available during warm-up or after a constant baseline. Ignore duplicate and out-of-order slots. A missing interval resets the baseline.
2. **Require confirmation at an hourly close.** A short needs `rate ≥ 0.000025`, `z ≥ 1.5`, `close ≥ EMA + 1.5 × ATR` and `RSI ≥ 60`. A long needs `rate ≤ −0.000025`, `z ≤ −1.5`, `close ≤ EMA − 1.5 × ATR` and `RSI ≤ 40`. Both need initialized indicators, positive ATR and `ADX ≤ 30`. Only a settlement from the same slot is eligible. Leave one full candle for execution before the next settlement.
3. **Wait for a retest.** Sell 0.25 ATR above the signal close or buy 0.25 ATR below it. Submit one post-only bracket per settlement at most. After the next bar's path, cancel any unfilled entry. A partial fill cancels the remainder immediately so the venue activates exits for the filled quantity. No pyramiding or same-slot retries.
4. **Size after tick rounding.** For one linear contract with multiplier `M`, budget `M × (|entry − stop| + maker × entry + taker × stop)` of risk. Divide 0.35% of marked equity by this amount. Cap entry notional at the smaller of 5,000 USDT and 0.5 times equity. Honor instrument maxima, floor with `Instrument.MakeQuantity`, recheck the caps and skip subminimum orders. Gaps, settlement costs and execution shortfalls can exceed the planned loss.
5. **Protect the fill.** Rest a reduce-only stop-market 1.75 signal ATR from the entry and a linked reduce-only limit at the signal EMA. Freeze both indicator references. After a favorable close of at least 1 ATR, move the stop to fee-adjusted breakeven or 1.25 ATR behind the close, whichever is tighter. Never loosen the stop. A new trigger only applies prospectively. Breakeven covers modeled trading fees, excluding funding and gaps.
6. **Reassess on settlement.** BYTEX settles funding before the strategy sees the update. For a short, exit when `z ≤ 0.25` or the rate is nonpositive. For a long, exit when `z ≥ −0.25` or the rate is nonnegative. Also flatten on an unavailable score, stale funding, missing protection or 24 hours since fill. Discretionary exits cancel working orders and use reduce-only market closes.
7. **Control losses.** At bar closes and settlements, mark equity as the USDT account total plus unrealized P&L. After a net cash loss, including fees and funding, wait 12 hours from the closing fill. A 5% drop from peak equity cancels orders, flattens and latches the strategy off for the rest of the run. Use a dedicated margin account for this one market. Stop unsubscribes, cancels and flattens. Stop and reset clear indicators, history, order references, cooldown and peak state.

### Trace the first trade

On 24 February the 00:00 UTC settlement was −0.00002970 (z ≈ −2.351). At 03:59:59.999 the close was 95,388.1 USDT, with RSI ≈ 36.76 and ADX ≈ 24.73. The strategy bid for 0.051 BTC at 95,301.1 USDT. The next candle traded down to 95,018.0, filling the bid. The earlier signal candle's low could not fill it.

At 08:00 the rate turned positive. The open long paid `0.051 × 95,834.2 × 0.00006881 = 0.33631192 USDT` after currency rounding. Then the strategy flattened at 95,747.6 USDT. The first position's 19.35786498 USDT realized P&L includes commissions. Subtract its separately booked funding payment for a 19.02155306 USDT net gain.

## Parameters

The payload specifies every model parameter. Rates and risk fractions are unitless decimals. Indicator periods count hourly bars.

| JSON key | Value | Meaning |
| --- | ---: | --- |
| `fundingWindow` | 42 | Prior eight-hour settlements |
| `entryZ` / `exitZ` | 1.5 / 0.25 | Entry threshold and normalization threshold in standard deviations |
| `minAbsRate` | 0.000025 | 0.25 basis points per settlement, with sign matching the shock |
| `emaPeriod` | 48 | Fair value and profit target |
| `atrPeriod` / `rsiPeriod` / `adxPeriod` | 14 / 14 / 14 | Wilder range, momentum and trend periods |
| `stretchAtr` / `retestAtr` | 1.5 / 0.25 | Required distance from the mean and additional passive entry offset, in ATR |
| `rsiExtreme` / `maxAdx` | 60 / 30 | Short RSI floor (long ceiling is 100 minus this) and ADX ceiling |
| `riskFraction` | 0.0035 | Planned price-and-fee risk per trade as a fraction of equity |
| `maxLeverage` / `maxNotional` | 0.5 / 5,000 | Entry exposure ceilings in equity multiples and USDT |
| `stopAtr` / `breakevenAtr` / `trailAtr` | 1.75 / 1 / 1.25 | Stop distance, protection threshold and trailing gap, in entry ATR |
| `maxHoldHours` / `cooldownHours` | 24 / 12 | Holding limit and pause after a losing close, in hours |
| `maxDrawdown` | 0.05 | Peak-to-current equity loss fraction that halts entries |

## Data and execution assumptions

The run covers **2025-01-01 00:00:00 through 2025-12-31 23:59:59.999999999 UTC**, including warm-up. The two streams contain 8,760 final one-hour last-trade bars and 1,095 eight-hour settlements. No synthetic history, credentials or subscription are required.

- The prep command downloads the [USDⓈ-M hourly klines](https://data.binance.vision/?prefix=data/futures/um/monthly/klines/BTCUSDT/1h/) and [funding rates](https://data.binance.vision/?prefix=data/futures/um/monthly/fundingRate/BTCUSDT/) directly from Binance. See the [public archive documentation](https://github.com/binance/binance-public-data) for monthly files and companion checksums.
- The [parser](prep/Binance2025.cs) uses `close_time` for both bar timestamps, keeping OHLC and BTC volume unavailable until the candle closes. It preserves the exchange's original `calc_time`, including millisecond offsets, and parses `last_funding_rate` as a signed decimal fraction, including scientific notation. It never backdates a rate or supplies the next one.
- The tool verifies each downloaded or cached ZIP against the embedded [SHA256SUMS](prep/SHA256SUMS) before parsing. It checks headers, month lengths, interval continuity, price and quantity increments and OHLC ranges. It writes a BYTEX `MarketArchive` with instrument metadata and Parquet bars and funding. It reads every record back before publishing. Rerunning verifies existing contents without appending. ZIPs and catalogs stay in the ignored `.local/` directory. A hash mismatch stops preparation.
- The symbol `BTCUSDT` maps to `bx-market:v2/BINANCE/BTCUSDT-PERP`. This is a linear BTC contract with multiplier 1, a 0.1 USDT tick, a 0.001 BTC lot and minimum size, and a 100 USDT minimum notional. Maker/taker fees are 2/5 basis points. The netting margin venue uses 2× account leverage, fixed initial/maintenance floors of 5%/2.5% and liquidation enabled. These are simulation assumptions. The archives do not contain account fee tiers or historical margin brackets.
- `ohlcPath` walks from the open to the nearer extreme, then the other extreme and the close. The venue matches resting orders before the strategy sees the final bar. Available-size fills share 1% of bar volume. A touch alone does not fill a resting limit. Stops can gap through their triggers. The seed is `2025`, latency and random one-tick slippage are zero. A plain market exit priced from a candle uses the engine's adverse midpoint estimate toward the high for buys or low for sells. End-of-run flattening is enabled.
- The engine applies funding once to the open position as `−signed BTC × last price × rate`, rounded to eight USDT decimals. It uses the simulator's last price in place of a separate mark-price stream. The strategy never books its own cash adjustment. This replay models settled rates only. A live stream of changing predictions would need a different ingestion policy.

### Sensitivity checks

Each row changes just the named setting in a temporary copy of `backtest.json`. The submitted configuration is unchanged. To repeat one, put the copy under `.local/`, pass that path to `--config` and use a separate `--output` directory.

| Change | Closed trades | Net P&L (USDT) | Max drawdown (USDT) |
| --- | ---: | ---: | ---: |
| Set `barExecution` to `highFirst` or `lowFirst` | 9 | +58.85279509 | 110.52930321 |
| Set `entryZ` to 1.25 | 18 | +120.39638295 | 119.01349313 |
| Set `entryZ` to 1.75 | 4 | +30.69675111 | 55.38820767 |
| Set `maxAdx` to 100 | 20 | +40.17040805 | 197.19580698 |
| Remove the `funding` data stream | 0 | 0 | 0 |

The number of trades is sensitive to the definition of an extreme. The last row is a negative control. With no settled observations the strategy never warms up, even though all hourly bars are present.

### Catalog cross-check

Two fresh Windows builds produced the following SHA-256 hashes. BYTEX generates unique segment and journal names, so compare the payloads by stream. The authoritative inputs are the ZIP digests below.

| File under `.local/catalog/` | SHA-256 |
| --- | --- |
| `bars/*/segments/*.parquet` | `edca476d2cad592f26b13ada98c47c0792fdbf949cd1c46994fa1644969e1175` |
| `funding/*/segments/*.parquet` | `a00ac07b4c7bd4bd98824493e6809892b1b018e24c4eab0b6932e6218b4e2b88` |
| `instruments/*.json` | `1104e313a778eb3e40045fbc614260cd14e94d4a164fc2a240bcf5978472a23b` |

### Monthly ZIP SHA-256

Each digest was checked against its adjacent Binance `.CHECKSUM` file. The base URL is `https://data.binance.vision/data/futures/um/monthly/`. Substitute the row's month in `klines/BTCUSDT/1h/BTCUSDT-1h-YYYY-MM.zip` and `fundingRate/BTCUSDT/BTCUSDT-fundingRate-YYYY-MM.zip`.

| Month | 1h kline ZIP | 8h funding ZIP |
| --- | --- | --- |
| 2025-01 | `9ebc05c9b3d5ab3591edf65bc5c7e5dbc2f96c1efc4adc4ea198c651a99a41b1` | `df725010d55458866eb5a47e9ee708c6796c9d7e77b14c38342cea11f381815e` |
| 2025-02 | `077d761098eb5f2dbde65457833b9edab41ea6475284a77fcce0d4bec1bfb5cf` | `e918b90fb33df3a3317feea13807a892047f1ec86eeac100bdb7b3dd83285d46` |
| 2025-03 | `08043384c3336b0fa3eeee06e113a6f1eceb6d3fbe7b2971e9b9fa83625fdfb9` | `a3b95cfb315641fbfddc61eb32adf2a2588afb7a3973a61f464aca007ad43e3f` |
| 2025-04 | `2adf7c1be412e43b04a128e997f4cb1e5e7f895f55b6e1bf66621807f221f274` | `01dbb7bd0135f98bd63bdde6b943cde1accc1770cabf92f68a1ec0653ced3888` |
| 2025-05 | `2e736b9e792d5ae9d4607d7426e4530020762cb898d580b18d3fb0faf9d2ba8e` | `e7355e2775b88009c984db1783bb8ed6b5f24ede2b52bb764151b5722d6a5e42` |
| 2025-06 | `d1d9d5dbc540c19dd882305937f864f59ffffe3f5449a6b05b3f95efe7ca4fbc` | `a1f4a40953740fa83ee9ad97776ff8325d1958654a67f1325614071a983819d4` |
| 2025-07 | `3f471677b97cd3c5c21e9c1420bd7d58c1fe4041a3d2e195369277298ca01ea2` | `b097dff828f6e43fece23db0d3cb98042a9d7bc19693b8cbfd051d88eb973b7b` |
| 2025-08 | `a240d3f766cd5c3db4e0702cf660ae54e327ec67aba169dda55abc90cae055f2` | `1180129860b6e196e8d70bb9719e81573aa6b4acb423ba5ee7f82f10c836f7ab` |
| 2025-09 | `b15817c45e6ca13a907772591664a57e00b711fecbd4285f2a16ced3c7023019` | `21dc6570fc6bffad0e7b5f9e99211b82ad07c95ab4f18c3a2daa3b95ec98344c` |
| 2025-10 | `b173469216acad36058ecfb0a5432471ec58b3c49032246d4d687dd3af8ae34a` | `9ecdedab6344fc4cdb154763266b8e09627a71c3cc5574cf868158b541c259c2` |
| 2025-11 | `75c4069b8ff93aa5e4064e885077426fd60f1cf6239a728b2d4ca543c0210d5a` | `23735400405627d610123e3a43db3e98ae7addb93459cd670e65a7659a5f081b` |
| 2025-12 | `41e977a06b7806ce1398aca5f9075befffd1e6303db891795f3b179c762709ec` | `35318b789f020b0e04c9043112480743855554e52e1d188437cbdaa67246d51d` |
