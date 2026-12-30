# Verification log — Depeg strategy

Run locally 2026-12-30 with the repository owner's approval to build and run
the engine. Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`,
.NET SDK 10.0.405.

| Check | Outcome |
| --- | --- |
| `dotnet build src/Bytex.Cli` | Succeeded, 0 warnings, 0 errors |
| Node catalog (`documents catalog`) | Verified exact node types/ports used: `data.bars`, `cond.compare`, `cond.any`, `cond.all`, `cond.holdFor`, `act.order`; multi-candle-series definitions with minute/hour/day/week/month aggregation |
| Binance archive availability | USD1USDT 1m/15m/1h/1d/1w/1mo Oct+Nov 2026 all HTTP 200; Dec 2026 monthly files not yet published (404), not used |
| Archive checksums | All 12 `.CHECKSUM` files verified OK with `sha256sum -c` |
| Depeg in data | Nov 1m low 0.94, min close 0.94035; first close < 0.995 at 2026-11-28 06:30 UTC; Oct min 1m close 0.99889, zero closes < 0.995 |
| Instrument fetch | `catalog fetch-instruments` BINANCE returned HTTP 451 (restricted location); supplied `usd1usdt-instrument.json` instead, fee 0.1% stated as assumption |
| Catalog import | 87,840 + 5,856 + 1,464 + 61 + 9 + 2 = 95,232 bars; `catalog check` clean |
| `documents validate --catalog` | Valid, 1 warning (`NO_EXIT`: exit is tiered sell orders in phases, not a `risk.exit` node) |
| Backtest run 1 (superseded by limitation fixes below) | 3 orders, 6 fills; sells 2026-11-28 06:30:59 @ 0.99488 and 06:41:59 @ 0.98722; buy-back 9,808.44 USD1 from 17:41:59; ending 9,808.44 USD1 + 89.52115792 USDT; fees 19.71176708 USDT |
| Backtest run 2 (determinism) | `result.json` identical to run 1 except `runStarted`, `runFinished`, `elapsedSeconds` timing fields; all figures identical |
| Duplicate check | GitHub issue search `repo:BYTEX-TRADE/bytex depeg`: 0 results. `stablecoin`: PR #4140 (buying stablecoin dips, opposite direction), issues #6317/#6318 (Kraken fees). No existing depeg-exit guard found in that search; search is lexical, not exhaustive |
| Submission | Nothing submitted, forked, starred or posted. Local pack only, awaiting owner approval |
| Expanded evidence 2026-12-30 | 160 simulation records, 9 stablecoins, 20 windows, 4 timeframes, 5 threshold variants (`evidence/records.csv`); 20 Binance archives SHA-256 verified against `.CHECKSUM` (`evidence/checksums.txt`); DAI/FRAX/USDD/MIM/LUSD/PYUSD/USR/USDR/hyUSD excluded, no Binance archive pair for event months; FRAX 2026 excluded, ticker is now governance token not stablecoin |
| Simulation cross-check | USD1 Nov 2026 simulation guard end 9,905.59 vs engine 9,897.86 valued (0.08% diff, close-fill vs bar-path fill); exit times match |
| Re-validate + rerun 2026-12-30 | `documents validate` valid, 1 `NO_EXIT` warning; engine backtest run twice, identical figures, only timing fields differ |

| Limitation fixes 2026-12-30 | Tick evaluation (`either` + `data.price` tier compares), 24h re-entry cooldown (`cond.time.afterBars` 1,440), `tierQuantity` parameter (default 5,000) added to `strategy.json` |
| Dynamic sizing tests | `act.scaleOut` 50% + `act.close`: validate valid, backtest **0 orders** (starting balance is not an open position). `data.position` quantity sizing: **0 orders** (quantity 0). `percentOfBalance` sizes from free quote balance (starts 0). Conclusion: percent-of-holding sizing not supported for held balance; parameterised instead |
| Parameterised balance test | 2,500 USD1 starting balance, `tierQuantity` 1,250: valid (2 warnings), 3 orders, ending 2,452.57 USD1 + 22.30135237 USDT, fees 4.92802063 USDT |
| Tick evaluation test | Validate valid, 2 warnings (`NO_EXIT`, tick evaluation). Bar-data backtest figures identical with tick nodes (catalog has bars only, no tick frames); tick benefit is live/paper only and unproven here |
| Final validate + backtest twice | Valid, 2 warnings. Both runs: 3 orders, 11 fills, sells 2026-11-28 06:30:59 @ 0.99488 and 06:41:59 @ 0.98722, buy-back 9,810.31 USD1 from 2026-11-29 10:49:59 (after cooldown), ending 9,810.31 USD1 + 89.23630686 USDT, fees 19.71205164 USDT, valued 9,899.45 USDT. Identical figures, timing fields only differ |
| Sensitivity evidence | `evidence/sensitivity.csv` 13 rows: slippage 0/10/25/50/100 bps, fees 0.05/0.1/0.2%, tier-1 confirmation 1/2/3/5/10 bars. Confirmation not adopted: 3 bars removes false exits (0/9) but worsens USD1/FDUSD exits and excl.-UST sum |
| Records rerun | 160 records regenerated with 24h cooldown in simulation; median clean-event guard-hold now -92.45 USDT; USD1 simulation 9,907.45 vs engine valued 9,899.45 (8.00 USDT, 0.08%) |
| Multi-venue / split-quote check | `act.order` has no instrument parameter in node catalog; orders act on primary instrument only. Second-venue confirmation and split exit to second quote not expressible; documented as cannot-fix, not faked |
