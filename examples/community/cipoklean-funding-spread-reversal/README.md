# Funding spread reversal

A BTC/ETH perpetual relative-value strategy that trades extreme differences in realized funding rates as a market-relative pair.

> When BTC funding is unusually rich relative to ETH funding, BTC longs are paying more than ETH longs. The document shorts BTC and buys ETH in approximately equal notional; when the spread is equally negative it reverses the legs. The bet is relative crowding unwinding, not a directional crypto view.

- Market: Binance USD-M `BTCUSDT-PERP` and `ETHUSDT-PERP`
- Bars: synchronized 4h close-stamped provider bars
- Signal: most recently settled 8h funding-rate spread
- Structure: pure version-2 JSON strategy document, no compiled plugin
- Result: reproducible engine backtest plus an independent Python verification script

## Why this matters

Perpetual funding is a direct positioning price: positive funding means longs pay shorts. A large BTC-minus-ETH funding spread says one market is more crowded long than the other. The strategy isolates that relative dislocation instead of shorting the market outright.

In the January 2024-November 2026 dataset used here, the absolute BTC/ETH funding spread had a median of about 0.00259 percentage points per 8h. The default 0.015 threshold is in roughly the top 2% of absolute observations: 52 of 3,195 shared funding rows meet or exceed it before overlap and holding-time constraints.

This is a small, slow research strategy, not a high-frequency funding capture system. Funding payments are only +34.71 USDT of the final account change; almost all of the reported P&amp;L comes from relative price movement after the funding extreme.

## How it works

```text
Binance Vision monthly archives
  BTC 4h klines + realized funding
  ETH 4h klines + realized funding
              |
              v
verified CSVs + local Parquet catalog
              |
              v
latest settled BTC funding - latest settled ETH funding
              |
              v
      abs(spread) >= 0.015%?
              |
      +-------+--------+
      |                |
 BTC too rich      ETH too rich
 short BTC        long BTC
 long ETH         short ETH
      |                |
      +-------+--------+
              |
   hold 12 x 4h bars (48h)
   or stop at -10% combined
              |
       flatten both legs
```

| Component | What it does |
| --- | --- |
| `strategy.json` | Computes the funding spread, opens both legs, synchronizes instrument routing, closes both legs after 12 completed 4h bars with reduce-only immediate-or-cancel limit orders, and applies the pair stop |
| `backtest.json` | Defines the margin netting venue, data ordering, latency, fill assumptions, starting balance, and document payload |
| `tools/download_binance_vision.py` | Downloads monthly Binance Vision zips, checks each zip against Binance's published `.CHECKSUM`, converts klines to close-stamped bars, and writes file manifests |
| `tools/prepare_catalog.py` | Builds the complete two-instrument catalog from the verified CSVs |
| `tools/ImportFunding.cs` | Imports realized funding rows into the catalog; `catalog import-csv` currently supports bars, quotes, and trades only |
| `tools/verify_result.py` | Independently checks data hashes, entry, exit, and stop timing, pair structure, P&amp;L, funding payments, and the ending-balance identity |
| `tools/run_parameter_study.py` | Runs the 60-run threshold/holding-period study and the 21-run pair-stop study, then writes `sensitivity.csv` and `stop_sensitivity.csv` |
| `result.json` | The engine output for the committed configuration |

## Trading rules

1. Use the most recently settled funding row visible at each primary BTC bar close. No future funding row is used.
2. Compute `spreadPct = (btcFundingRate - ethFundingRate) * 100`, so 0.015 means 0.015 percentage points per 8h.
3. If `spreadPct >= 0.015`, sell BTC perpetual and buy ETH perpetual.
4. If `spreadPct <= -0.015`, buy BTC perpetual and sell ETH perpetual.
5. Each leg uses 7.5% of the free USDT balance, so initial gross exposure is about 15% before rounding.
6. Enter both legs as immediate-or-cancel limit orders priced at their own instrument's bar close. Wiring the instrument-specific close into the order is deliberate: it is what makes multi-instrument sizing use the correct leg price in this engine version.
7. Hold for 12 completed 4h bars, measured as 48 hours fill-to-fill in the backtest, then flatten both legs with reduce-only immediate-or-cancel limit orders priced at each instrument's bar close, symmetric with the entry.
8. Close both legs early, at market, if their combined adverse move reaches 10% at a 4h close; then open nothing for 12 bars.
9. One pair at a time. Re-entry is allowed only after both legs have been closed.

The time exit uses limit orders at the bar close rather than market orders. Engine 1.0.1 fills a market order priced from a candle close partway toward the bar's adverse extreme. An earlier version of this strategy that closed every pair at market lost money on 1.0.1 for that reason, so the reported result depends on the limit exits filling at the close. Each time exit closes the exact open leg quantity read from a per-instrument position node.

Instrument routing uses the document runtime's rule that a node's instrument is inferred from its upstream data inputs. The `btcBarValid` and `ethBarValid` gates keep the hold timer on valid bars; each exit order routes to its own leg through its price input (`btcBars:close` or `ethBars:close`) and the matching position node, and `ethPosition` is routed to the ETH leg by feeding `ethBars:close` into its otherwise-unused risk input. These are wiring adapters, not additional trading conditions.

### Pair stop

At each 4h close the document adds the two legs' percentage moves since entry. If the combined adverse move is 10% or more before the time exit is due, it closes both legs with reduce-only market orders and opens no new pair for the next 12 bars. Each leg is about 7.5% of the free balance, so a 10% combined move is a loss of about 0.75% of the account before fees, slippage, and any further move before the exit fills. The stop watches the pair rather than each leg, because stopping one leg alone would leave the other as an outright directional position.

This is an emergency limit. It is only checked at 4h closes, so a fast move can go well past 10% first. It never triggered at the default settings in this sample, and the reported trades are identical with and without it. The level was chosen after testing: 5% was the first choice, and every tighter level from 2% to 6% ended with a lower balance than no stop (see "Pair stop levels").

## Dataset and exact inputs

Source: Binance Vision public monthly archives under `data/futures/um/monthly/`:

- `klines/BTCUSDT/4h` and `klines/ETHUSDT/4h`
- `fundingRate/BTCUSDT` and `fundingRate/ETHUSDT`
- months `2024-01` through `2026-11`, inclusive

The downloader checks every monthly zip against the `.CHECKSUM` file published beside it before reading it. Generated row counts and SHA-256 digests:

| File | Rows | SHA-256 |
| --- | ---: | --- |
| `data/btcusdt/btcusdt-perp-4h-close-stamped.csv` | 6,390 | `bcfc9729142eaca4f55b3b0078fc68c5a3ee55039c6993b05019cc6d5deae495` |
| `data/btcusdt/btcusdt-perp-funding.csv` | 3,195 | `1b87ba57f9c41b183d7e72de5064d01742819ecc947b1040bd8ddbf5c3fb6c8f` |
| `data/ethusdt/ethusdt-perp-4h-close-stamped.csv` | 6,390 | `a45079658859ca3057ebe631d1079b4d8cbf2ad36cc65398fa27d8cbf1658e44` |
| `data/ethusdt/ethusdt-perp-funding.csv` | 3,195 | `70ad63fab219297d1a82f8e9c1294fdc56cf33131adfef39b140db48b7fecf2f` |

The bar range is 2024-01-01 04:00 UTC through 2026-12-01 00:00 UTC. Funding coverage ends at 2026-11-30 16:00 UTC. Raw kline open times are converted to the exact close instant (`open + 4h`, equivalent to Binance's `close_time + 1ms`), matching the close-stamped convention used by Bytex provider candles.

No market data or generated catalog files are committed. They are recreated locally by the commands below.

## Try it: exact reproduction

Requirements: Engine 1.0.1 or later, .NET 10 SDK, Python 3, and network access to `data.binance.vision`. Run everything from the repository root.

1. Download the verified data and build the catalog.

   ```sh
   python3 examples/community/cipoklean-funding-spread-reversal/tools/prepare_catalog.py
   ```

   The catalog should contain 19,170 rows in four datasets: 6,390 bars per instrument and 3,195 funding rows per instrument. For a rebuild after the first run, add `--replace`; if the data directory is already present, `--skip-download` reuses it, and `verify_result.py` still checks the expected row counts and hashes.

2. Validate the document.

   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate \
     --document examples/community/cipoklean-funding-spread-reversal/strategy.json \
     --catalog examples/community/cipoklean-funding-spread-reversal/catalog \
     --environment backtest
   ```

   Expected: `Funding spread reversal: valid (0 warnings)`.

3. Run the backtest.

   ```sh
   dotnet run --project src/Bytex.Cli -- backtest \
     --config examples/community/cipoklean-funding-spread-reversal/backtest.json \
     --output examples/community/cipoklean-funding-spread-reversal/reports
   ```

4. Independently verify the generated result.

   ```sh
   python3 examples/community/cipoklean-funding-spread-reversal/tools/verify_result.py \
     --result examples/community/cipoklean-funding-spread-reversal/reports/cipoklean-funding-spread-reversal/result.json
   ```

   Expected final line approximately:

   ```text
   VERIFY RESULT PASS: end 102019.20 USDT, total PnL 2019.20 USDT, max drawdown 0.83%, profit factor 1.21
   ```

   Running the script without `--result` checks the committed `result.json`.

The committed `result.json` is the output of this exact configuration on Engine 1.0.1 (`main` at commit `0cc833d`). Wall-clock fields such as `runStarted`, `runFinished`, and `elapsedSeconds` differ between runs; the trading outputs do not.

### Engine version

Use Engine 1.0.1 or later. On the 0.11.0 preview, a position node for the second instrument reads the primary instrument's price, so the ETH leg's return is calculated from the BTC price and the pair stop fires on 17 of 33 pairs. Engine 1.0.1 fixed this.

## Reported result

All amounts are USDT. The account starts with 100,000 USDT. These are the values in the committed `result.json`, produced by Engine 1.0.1.

| Metric | Value |
| --- | ---: |
| Data elements processed | 19,170 |
| Entry/exit orders | 136 |
| Position legs | 68, all closed |
| Complete market-relative pairs | 34 |
| Pair winners / losers | 21 / 13 |
| Leg win rate | 55.9% |
| Average fill-to-fill holding time | 48h |
| Ending account balance | 102,019.19669765 |
| Account balance change | +2,019.19669765 (+2.0192%) |
| Position P&amp;L after commissions | +1,984.48186896 |
| Engine `totalPnl`, funding included | +2,019.19669765 |
| Funding payments, independently summed | +34.71482869 |
| Commissions | 515.31939104 |
| Maximum drawdown reported by engine | 835.44 (0.8268%) |
| Profit factor | 1.2098 |
| Sharpe / Sortino reported by engine | 0.65 / 1.05 |
| Liquidations / faulted strategies | 0 / 0 |

The accounting identity is exact:

```text
position PnL 1,984.48186896 + funding 34.71482869
= account balance change 2,019.19669765
```

`verify_result.py` reports position P&amp;L and funding separately, because Engine 1.0.1 combines them in `totalPnl`.

Yearly pair-level position P&amp;L was positive in each calendar year, but the sample is small:

| Year | Pairs | Pair position P&amp;L | Winning pairs |
| --- | ---: | ---: | ---: |
| 2024 | 19 | +1,133.78 | 10 |
| 2025 | 3 | +415.27 | 2 |
| 2026 | 12 | +435.44 | 9 |

Fees and leverage are explicit. Every fill pays the Binance USD-M taker fee of 0.05% (0.0005), set in the two `instrument.*.instrument` files, and the venue uses 2x default leverage with margin liquidation enabled, set in `backtest.json`. Gross position P&amp;L before commissions was about 2,499.80 USDT, so commissions consumed about 20.6% of gross trading gains. That cost is inherent in a four-fills-per-pair taker model: both legs pay a taker fee on entry and again on exit.

## Sensitivity and chronological split, not proof

`tools/run_parameter_study.py` uses the engine's batch runner to cross five funding thresholds and four holding periods over three windows: 2024-2025, calendar 2026, and the full sample. It writes `sensitivity.csv`; 60 of 60 batch runs finished with no failures. All of them use the default 10% pair stop. The committed point uses a round 0.015%/8h threshold and a 48-hour (12-bar) hold. These are round numbers chosen for the committed example, not the grid's best-performing cell; the holding period in particular was shortened to 48h during development from longer values, so do not read it as an untouched prior.

At the committed 0.015 / 12-bar point, the chronological split is positive in both windows but small in the later one. Engine period endpoints are inclusive, so the training run ends at the final 2025 close strictly before the boundary (2025-12-31 20:00 UTC) rather than sharing the 2026-01-01 00:00 bar with validation. Each window is a fresh 100,000 USDT run starting flat. If a window ends with a pair still open, the study marks it to market: `economicEquity` is the cash `endingBalance` (which already includes funding) plus any open-position unrealized P&amp;L, `accountReturnPct` uses that economic equity, and `openLegs` discloses the unfinished legs.

| Window | Pairs | Pair winners | Economic equity | Economic return | Position P&amp;L | Funding | Max drawdown | Profit factor |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2024-2025 | 22 | 12 | 101,574.62677125 | +1.5746% | +1,549.04266808 | +25.58410317 | 0.8268% | 1.2681 |
| 2026 validation | 12 | 9 | 100,431.03230684 | +0.4310% | +422.09126640 | +8.94104044 | 0.6572% | 1.1162 |

This is a useful chronological check, not a pristine out-of-sample experiment: the full dataset was inspected during development before the split was formalized. The validation sample is only 12 pairs and its mean pair P&amp;L is not statistically significant (simple t-statistic about 0.52).

The full-sample grid below uses economic return percentages, including unrealized P&amp;L when present and funding, for threshold in percent per 8h and holding period in 4h bars. It tests parameter fragility; it is not validation.

| Threshold \ Hold | 12 | 18 | 24 | 30 |
| ---: | ---: | ---: | ---: | ---: |
| 0.010 | 2.08 | 0.02 | 1.49 | 3.35 |
| 0.0125 | 3.21 | 2.07 | 0.99 | 1.02 |
| 0.015 | **2.02** | 1.77 | 1.09 | 0.53 |
| 0.0175 | 3.02 | 3.42 | 1.41 | 1.20 |
| 0.020 | 1.39 | 1.90 | 1.01 | 0.49 |

Four train grid points at the lowest 0.010 threshold end with one still-open pair (two legs); the study marks those legs to market (cash `endingBalance` plus unrealized) instead of mistaking the cash balance for equity. All 20 nearby full-sample grid points ended positive, 38 of 40 train/validation grid points ended positive, and the highest profit factors clustered at the more extreme 0.0175-0.020 thresholds. That pattern is consistent with the hypothesis, but it does not establish statistical significance. At the default point there are only 34 full-sample pairs; the mean pair position P&amp;L has a simple t-statistic of about 1.27. Treat the result as a reproducible hypothesis with encouraging evidence, not as demonstrated alpha.

### Pair stop levels

`stop_sensitivity.csv` varies only the pair stop, over the same three windows. Full sample:

| Pair stop | Pairs stopped | Ending balance | Max drawdown | Worst pair (position P&amp;L) |
| ---: | ---: | ---: | ---: | ---: |
| 2% | 6 | 101,483.27 | 0.920% | -578.73 |
| 3% | 4 | 101,925.86 | 0.842% | -802.01 |
| 4% | 4 | 101,462.73 | 0.912% | -797.01 |
| 5% | 3 | 101,220.55 | 1.174% | -723.98 |
| 6% | 2 | 101,451.14 | 0.945% | -669.70 |
| 8% | 0 | 102,019.20 | 0.827% | -592.10 |
| **10%** | 0 | 102,019.20 | 0.827% | -592.10 |

The largest combined adverse move at a 4h close in this sample was 6.96%. Tighter stops did not reduce the full-sample drawdown. At 5%, each of the three stopped pairs lost more than it did when held to the time exit. The 10% level is therefore protection against moves larger than any in this sample, and this backtest cannot show how well it would work in one. In the threshold and holding-period grid, the 10% stop did trigger in some 24-bar and 30-bar runs, where it helped in some cells and hurt in others.

To reproduce both studies after building the catalog:

```sh
python3 examples/community/cipoklean-funding-spread-reversal/tools/run_parameter_study.py
```

## Timing and execution assumptions

1. Funding is used only after its own timestamp is visible. Some Binance rows are stamped one millisecond after the exact 00/08/16 UTC boundary; those rows cannot affect the bar closing one millisecond earlier and are first acted on at the next 4h close.
2. `backtest.json` deliberately orders the secondary ETH bars, then both funding datasets, then the primary BTC bars. Bytex's stable timestamp merge makes current funding visible before the primary-bar evaluation at exact timestamp ties while keeping secondary bars synchronized first.
3. Venue latency is one second. Order event times are therefore one second after the decision bar.
4. The document adds one to the position cache's zero-based `barsHeld` before comparing it with `holdBars`; the independent verifier checks the resulting 48h fill-to-fill duration rather than trusting that node's label.
5. Because the input is 4h bars rather than tick or book data, the simulator still uses the last bar close as the available price. It cannot model price movement inside that one second or intrabar queue position.
6. Entry and time-exit orders are all IOC limits at the close and the configuration uses `probFillOnLimit: 1`, so in the simulation every leg fills completely at the close on both entry and exit. Real markets can partially fill or miss one leg, leaving unwanted directional exposure, and a reduce-only limit that does not fill would leave a leg open; the backtest does not model that.
7. Margin liquidation is enabled and no liquidation occurred. Gross exposure is small enough that this is expected in the sample, not a guarantee.

## Safety and guardrails

1. This is a reproducible research example, not investment advice and not a live-ready execution system.
2. Pair entry is not atomic. A live deployment needs explicit detection and remediation for partial or missing legs.
3. The pair stop is checked only at 4h closes and uses market orders, so the loss can exceed the 10% level. A live deployment should add intrabar monitoring, account-level loss limits, and operationally safe kill logic.
4. The dataset covers one market regime and only BTC/ETH on Binance. Do not extrapolate to other pairs, venues, or future periods without new evidence.
5. The grid and chronological split above do not remove selection bias. They guard against a single fragile parameter point, but the full dataset informed development.
6. Funding rates, fee tiers, contract specifications, and venue behavior can change. Recheck instrument metadata and fees before any new run.

## Repository structure

```text
cipoklean-funding-spread-reversal/
├── .gitignore
├── README.md
├── strategy.json
├── backtest.json
├── result.json
├── sensitivity.csv
├── stop_sensitivity.csv
├── instrument.binance-btcusdt-perp.instrument
├── instrument.binance-ethusdt-perp.instrument
└── tools/
    ├── download_binance_vision.py
    ├── prepare_catalog.py
    ├── verify_result.py
    ├── run_parameter_study.py
    ├── ImportFunding.cs
    └── ImportFunding.csproj
```

Generated locally and intentionally not committed:

```text
data/       verified CSVs and manifests
catalog/    local Parquet catalog
reports/    fresh engine outputs
tools/bin/  local .NET build output
tools/obj/  local .NET build output
```

These paths are listed in the directory's `.gitignore` and are not part of the submission. Note that `ShippedExampleTests` scans every `*.json` under `examples/`, so after you reproduce the backtest locally the generated `catalog/`, `data/`, and `reports/` JSON files are present on disk and that test will report them as unreadable strategy documents. Remove those three directories before running the full test suite locally; a fresh checkout that only contains the committed files is unaffected.

## Verification performed for this submission

All of these were run on Engine 1.0.1 (`main` at `0cc833d`).

- Document validation exited 0 with 0 warnings, both with catalog context and without.
- Three repeated backtests each produced byte-identical `positions.csv`, `fills.csv`, `funding.csv`, `accounts.csv`, `orders.csv`, and `equity_USDT.csv`.
- Independent replay from the CSV data matched all 34 engine entry times, exit times, and directions exactly.
- The pair stop does not trigger in the default run, so the same replay was checked on five runs with tighter stops (2% to 6%), where it triggered 2 to 6 times. Every stop time, exit, and pause matched. A run without the pause was correctly rejected.
- Independent entry-notional check found BTC/ETH leg ratios from 0.9891 to 0.9999.
- Independent leg P&amp;L recomputation matched exactly: price movement less entry and exit commissions.
- Independent funding-payment recomputation matched within 5e-9 USDT per payment.
- Position P&amp;L plus funding reconciled exactly to the ending account balance.
- Both parameter studies were run twice with byte-identical output and no failed runs: `sensitivity.csv` SHA-256 `dd4af838c2a62335e5c41274a14085b3e2396f4b5abf9453fcaad8eb82332f81`, `stop_sensitivity.csv` SHA-256 `1ede3a12b03dc1d33172b15ef552a356f05526526c6b9bf1000937d10a856013`.
- The engine build passed with 0 warnings and 0 errors, and the full test suite passed with this directory added: 7,913 passed, 0 failed, 24 skipped.

## AI disclosure

This submission was designed and implemented with AI assistance. The data downloads, validation, backtests, repeated determinism checks, sensitivity runs, and independent reconciliation were executed locally; no performance figure in this README is copied from unrun model output.
