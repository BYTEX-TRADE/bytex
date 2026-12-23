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
              |
       flatten both legs
```

| Component | What it does |
| --- | --- |
| `strategy.json` | Computes the funding spread, opens both legs, synchronizes instrument routing, and closes both legs after 12 completed 4h bars with reduce-only immediate-or-cancel limit orders at each bar close |
| `backtest.json` | Defines the margin netting venue, data ordering, latency, fill assumptions, starting balance, and document payload |
| `tools/download_binance_vision.py` | Downloads monthly Binance Vision zips, checks each zip against Binance's published `.CHECKSUM`, converts klines to close-stamped bars, and writes file manifests |
| `tools/prepare_catalog.py` | Builds the complete two-instrument catalog from the verified CSVs |
| `tools/ImportFunding.cs` | Imports realized funding rows into the catalog; `catalog import-csv` currently supports bars, quotes, and trades only |
| `tools/verify_result.py` | Independently checks data hashes, signal timing, pair structure, P&amp;L, funding payments, and the ending-balance identity |
| `tools/run_parameter_study.py` | Generates and runs the 60-run threshold/holding-period batch study, then writes `sensitivity.csv` |
| `result.json` | The engine output for the committed configuration |

## Trading rules

1. Use the most recently settled funding row visible at each primary BTC bar close. No future funding row is used.
2. Compute `spreadPct = (btcFundingRate - ethFundingRate) * 100`, so 0.015 means 0.015 percentage points per 8h.
3. If `spreadPct >= 0.015`, sell BTC perpetual and buy ETH perpetual.
4. If `spreadPct <= -0.015`, buy BTC perpetual and sell ETH perpetual.
5. Each leg uses 7.5% of the free USDT balance, so initial gross exposure is about 15% before rounding.
6. Enter both legs as immediate-or-cancel limit orders priced at their own instrument's bar close. Wiring the instrument-specific close into the order is deliberate: it is what makes multi-instrument sizing use the correct leg price in this engine version.
7. Hold for 12 completed 4h bars, measured as 48 hours fill-to-fill in the backtest, then flatten both legs with reduce-only immediate-or-cancel limit orders priced at each instrument's bar close, symmetric with the entry.
8. One pair at a time. Re-entry is allowed only after both legs have been closed.

Exits are deliberately limit orders at the bar close rather than plain market orders. A market order priced from a candle close is filled by some engine builds at a tick-rounded estimate partway toward the bar's adverse extreme, which taxes every exit and makes the backtest sensitive to that one modelling choice. A reduce-only limit at the close fills at the close or better and sidesteps it, so the trades and ending balance are identical on the 0.11.0 preview and on the released Engine 1.0.1 (see "Engine-version stability" below). Each exit closes the exact open leg quantity read from a per-instrument position node; the phase returns to the entry state on the exit's submission pulse, matching the one-pair-at-a-time re-entry timing.

Instrument routing uses the document runtime's rule that a node's instrument is inferred from its upstream data inputs. The `btcBarValid` and `ethBarValid` gates keep the hold timer on valid bars; each exit order routes to its own leg through its price input (`btcBars:close` or `ethBars:close`) and the matching position node, and `ethPosition` is routed to the ETH leg by feeding `ethBars:close` into its otherwise-unused risk input. These are wiring adapters, not additional trading conditions.

There is no price stop-loss. Risk is limited by small gross exposure, opposed legs, low leverage use, and the fixed time exit. That is a deliberate simplification, not a claim that the strategy is safe for unattended live trading. Because there is no protective stop, document validation emits one advisory `NO_EXIT` warning; the document is otherwise valid and the command exits 0.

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

Requirements: .NET 10 SDK, Python 3, and network access to `data.binance.vision`. Run everything from the repository root.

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

   Expected: `Funding spread reversal: valid (1 warnings)`. The single warning is the advisory `NO_EXIT` described under "Trading rules": the strategy has no price stop by design. Validation still exits 0, so this passes the CI validation step.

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

   That is the output on Engine 1.0.1. On the 0.11.0 preview, and for the committed `result.json`, the total PnL reads 1984.48 because that engine leaves funding out of the figure (see "Engine-version stability").

The committed `result.json` is the output of this exact configuration on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (`metadata.createdWith` in the document is bytex 0.11.0). Wall-clock fields such as `runStarted`, `runFinished`, and `elapsedSeconds` naturally differ between runs; deterministic trading outputs do not. In three repeated local runs the generated `positions.csv`, `fills.csv`, `funding.csv`, `accounts.csv`, `orders.csv`, and `equity_USDT.csv` were byte-identical.

### Engine-version stability

The trades and ending balance reproduce on two engine versions. On the 0.11.0 preview (commit `a0e400c`) and on the released Engine 1.0.1 (`main` at commit `0cc833d`), this document and dataset end at the same cash balance of 102,019.19669765 USDT with the same 34 pairs, the same 136 fills, the same per-leg quantities and prices, and the same +34.71 USDT funding. Each engine was run three times and produced byte-identical CSV artifacts. The result is independent of the engine's market-order candle-fill rule because every entry and exit is a limit order at the bar close; a market-exit version of the same idea pays roughly half a percent (median 0.39%, mean 0.49%) of notional to adverse candle fills on each 1.0.1 market exit, which turns the full-sample result negative there and does not reproduce across versions. The remaining difference is reporting: 1.0.1 includes funding in its equity and P&amp;L statistics and 0.11.0 does not. The committed `result.json` is the 0.11.0 output, so a rerun on 1.0.1 compares as follows:

| Statistic | Committed (0.11.0) | Rerun on 1.0.1 |
| --- | ---: | ---: |
| `endingBalance` | 102,019.19669765 | 102,019.19669765 |
| `totalPnl` and `realizedPnl` | 1,984.48186896 | 2,019.19669765 |
| `maxDrawdown` | 838.24875765 (0.8296%) | 835.44471331 (0.8268%) |
| `sharpeRatio` | 0.6410 | 0.6533 |
| `sortinoRatio` | 1.0224 | 1.0451 |
| `profitFactor` | 1.2098 | 1.2098 |

## Reported result

All amounts are USDT. The account starts with 100,000 USDT. These are the values in the committed `result.json`, produced by the 0.11.0 preview.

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
| Engine position P&amp;L metric | +1,984.48186896 |
| Funding payments, independently summed | +34.71482869 |
| Commissions | 515.31939104 |
| Maximum drawdown reported by engine | 838.25 (0.8296%) |
| Profit factor | 1.2098 |
| Sharpe / Sortino reported by engine | 0.64 / 1.02 |
| Liquidations / faulted strategies | 0 / 0 |

The accounting identity is exact:

```text
position PnL 1,984.48186896 + funding 34.71482869
= account balance change 2,019.19669765
```

On the 0.11.0 preview, the engine's position-P&amp;L and equity figures omit funding payments even though its ending balance includes them; Engine 1.0.1 includes them in all three. `verify_result.py` therefore reports both components instead of hiding the difference. Adding cumulative funding back to the equity curve changes maximum drawdown only slightly in this run, to about 835.44 USDT (0.8268%), because funding is small here.

Yearly pair-level position P&amp;L was positive in each calendar year, but the sample is small:

| Year | Pairs | Pair position P&amp;L | Winning pairs |
| --- | ---: | ---: | ---: |
| 2024 | 19 | +1,133.78 | 10 |
| 2025 | 3 | +415.27 | 2 |
| 2026 | 12 | +435.44 | 9 |

Fees and leverage are explicit. Every fill pays the Binance USD-M taker fee of 0.05% (0.0005), set in the two `instrument.*.instrument` files, and the venue uses 2x default leverage with margin liquidation enabled, set in `backtest.json`. Gross position P&amp;L before commissions was about 2,499.80 USDT, so commissions consumed about 20.6% of gross trading gains. That cost is inherent in a four-fills-per-pair taker model: both legs pay a taker fee on entry and again on exit.

## Sensitivity and chronological split, not proof

`tools/run_parameter_study.py` uses the engine's batch runner to cross five funding thresholds and four holding periods over three windows: 2024-2025, calendar 2026, and the full sample. It writes `sensitivity.csv`; 60 of 60 batch runs finished with no failures. The committed point uses a round 0.015%/8h threshold and a 48-hour (12-bar) hold. These are round numbers chosen for the committed example, not the grid's best-performing cell; the holding period in particular was shortened to 48h during development from longer values, so do not read it as an untouched prior.

At the committed 0.015 / 12-bar point, the chronological split is positive in both windows but small in the later one. Engine period endpoints are inclusive, so the training run ends at the final 2025 close strictly before the boundary (2025-12-31 20:00 UTC) rather than sharing the 2026-01-01 00:00 bar with validation. Each window is a fresh 100,000 USDT run starting flat. If a window ends with a pair still open, the study marks it to market: `economicEquity` is the cash `endingBalance` (which already includes funding) plus any open-position unrealized P&amp;L, `accountReturnPct` uses that economic equity, and `openLegs` discloses the unfinished legs. This valuation is deliberately independent of whether the engine folds funding into its `totalPnl` statistic, so the number is the same whether the study is rerun on the 0.11.0 preview or on Engine 1.0.1. The `positionPnl` and `maxDrawdownPercent` columns do depend on the engine version, because 1.0.1 includes funding in both. The committed `sensitivity.csv` and the table below use the 0.11.0 values.

| Window | Pairs | Pair winners | Economic equity | Economic return | Position P&amp;L | Funding | Max drawdown | Profit factor |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2024-2025 | 22 | 12 | 101,574.62677125 | +1.5746% | +1,549.04266808 | +25.58410317 | 0.8296% | 1.2681 |
| 2026 validation | 12 | 9 | 100,431.03230684 | +0.4310% | +422.09126640 | +8.94104044 | 0.6610% | 1.1162 |

This is a useful chronological check, not a pristine out-of-sample experiment: the full dataset was inspected during development before the split was formalized. The validation sample is only 12 pairs and its mean pair P&amp;L is not statistically significant (simple t-statistic about 0.52).

The full-sample grid below uses economic return percentages, including unrealized P&amp;L when present and funding, for threshold in percent per 8h and holding period in 4h bars. It tests parameter fragility; it is not validation.

| Threshold \ Hold | 12 | 18 | 24 | 30 |
| ---: | ---: | ---: | ---: | ---: |
| 0.010 | 2.08 | 0.02 | 1.58 | 3.39 |
| 0.0125 | 3.21 | 2.07 | 0.87 | 0.77 |
| 0.015 | **2.02** | 1.77 | 0.95 | 0.29 |
| 0.0175 | 3.02 | 3.42 | 2.03 | 1.94 |
| 0.020 | 1.39 | 1.90 | 1.25 | 0.65 |

Four train grid points at the lowest 0.010 threshold end with one still-open pair (two legs); the study marks those legs to market (cash `endingBalance` plus unrealized) instead of mistaking the cash balance for equity. All 20 nearby full-sample grid points ended positive, 39 of 40 train/validation grid points ended positive, and the highest profit factors clustered at the more extreme 0.0175-0.020 thresholds. That dose-response pattern supports the hypothesis, but it does not establish statistical significance. At the default point there are only 34 full-sample pairs; the mean pair position P&amp;L has a simple t-statistic of about 1.27. Treat the result as a reproducible hypothesis with encouraging evidence, not as demonstrated alpha.

To reproduce the complete study after building the catalog:

```sh
python3 examples/community/cipoklean-funding-spread-reversal/tools/run_parameter_study.py
```

## Timing and execution assumptions

1. Funding is used only after its own timestamp is visible. Some Binance rows are stamped one millisecond after the exact 00/08/16 UTC boundary; those rows cannot affect the bar closing one millisecond earlier and are first acted on at the next 4h close.
2. `backtest.json` deliberately orders the secondary ETH bars, then both funding datasets, then the primary BTC bars. Bytex's stable timestamp merge makes current funding visible before the primary-bar evaluation at exact timestamp ties while keeping secondary bars synchronized first.
3. Venue latency is one second. Order event times are therefore one second after the decision bar.
4. The document adds one to the position cache's zero-based `barsHeld` before comparing it with `holdBars`; the independent verifier checks the resulting 48h fill-to-fill duration rather than trusting that node's label.
5. Because the input is 4h bars rather than tick or book data, the simulator still uses the last bar close as the available price. It cannot model price movement inside that one second or intrabar queue position.
6. Entry and exit orders are all IOC limits at the close and the configuration uses `probFillOnLimit: 1`, so in the simulation every leg fills completely at the close on both entry and exit. Real markets can partially fill or miss one leg, leaving unwanted directional exposure, and a reduce-only limit that does not fill would leave a leg open; the backtest does not model that.
7. Margin liquidation is enabled and no liquidation occurred. Gross exposure is small enough that this is expected in the sample, not a guarantee.

## Safety and guardrails

1. This is a reproducible research example, not investment advice and not a live-ready execution system.
2. Pair entry is not atomic. A live deployment needs explicit detection and remediation for partial or missing legs.
3. There is no catastrophic stop. A live deployment should add pair-level loss limits and operationally safe kill logic.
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

- Release-configuration engine build passed with 0 warnings and 0 errors.
- Document validation with catalog context and the CI no-catalog command both exited 0 with the single advisory `NO_EXIT` warning described under "Trading rules" (no price stop by design).
- Backtest exit code 0 in repeated runs on both engine versions.
- On the 0.11.0 preview engine and on the released Engine 1.0.1, three repeated final backtests each produced byte-identical `positions.csv`, `fills.csv`, `funding.csv`, `accounts.csv`, `orders.csv`, and `equity_USDT.csv`, and the two engines produced the same 136-fill trade set and the same 102,019.19669765 USDT ending balance.
- Independent signal replay matched all 34 engine entry times and directions exactly.
- Independent entry-notional check found BTC/ETH leg ratios from 0.9891 to 0.9999.
- Independent leg P&amp;L recomputation matched exactly: price movement less entry and exit commissions.
- Independent funding-payment recomputation matched within 5e-9 USDT per payment.
- Position P&amp;L plus funding reconciled exactly to the ending account balance; the independent verifier passed on both engine versions.
- The 60-run parameter-study batch completed with 60 finished and 0 failed runs; two repeated studies produced byte-identical `sensitivity.csv` output on 0.11.0 (SHA-256 `58eb5fb6ea99555fa14ace1d070dc7f84d341b0ea3a134699582282d5e1ddc5a`). Two further studies on Engine 1.0.1 were byte-identical to each other (SHA-256 `0b62336712a3c0f4b399f545591da5aa6ae37445f96d5ea0ca16b69e0a863b5d`). Between the two engines, only the `positionPnl` and `maxDrawdownPercent` columns differ; trade counts, balances, economic equity, returns, funding, commissions, and profit factors match in all 60 rows.
- On Engine 1.0.1 (`main` at `0cc833d`) with this directory added, the build passed with 0 warnings and 0 errors and the full test suite passed: 7,913 passed, 0 failed, 24 skipped. On the older 0.11.0 preview, `ShippedExampleTests` fails on the required `result.json` because of `BYTEX-TRADE/bytex#4`; Engine 1.0.1 reads that file correctly.

## AI disclosure

This submission was designed and implemented with AI assistance. The data downloads, validation, backtests, repeated determinism checks, sensitivity runs, and independent reconciliation were executed locally; no performance figure in this README is copied from unrun model output.
