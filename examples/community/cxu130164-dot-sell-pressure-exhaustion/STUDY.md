# Does the D/V filter do more than save fees?

The [one-lot example](README.md) puts one signal exactly on a boundary. This study excludes that entire tape. It asks what the filter costs or saves **without inserting a trade**. All inputs are synthetic. Volume has no planted relationship to the next return.

## The first result did not hold up

On each path, start two fresh BYTEX cash accounts at 10,000 USDT. **On** uses the submitted policy. **Off** sets only `skipAttenuation: true`: omit `D₂/V₂ ≤ ½ × D₁/V₁` but still require `V₂ ≥ V₁`, two red candles per block, the drop, reclaim and floor, and the same sizing and exits. The primary setting is noise, 10 basis points per fill and a 0.001 share of bar volume.

| Noise seeds | Trades on / off | Mean net on / off | Net difference | Gross difference | Fees saved | Versus same count |
|---|---:|---:|---:|---:|---:|---:|
| 1–24 | 132 / 186 | −3.14 / −23.15 | +20.01 | +15.95 | +4.06 | +9.53 |
| 25–120, separate check | 528 / 750 | −14.90 / −18.31 | +3.41 | −0.55 | +3.96 | −3.02 |

Trade counts are totals. Money columns are **means of paired path results in USDT**, rounded for display. Net difference = gross on minus off + fees off minus on. `+3.41` means a smaller loss, not a profit. With the filter on, exposure fell from 6,919 to 4,862 position-hours in the second row. Costs more than explain the net difference there. The price process has no designed drift on these paths apart from cent rounding, so a large gross difference in a small sample is a warning, not a reason to trade.

The second row was planned **after** seeing the first, not as part of the original grid. It uses the next 96 seeds, with no tuning or pooling with the first 24. The paired differences were positive / tied / negative on 46 / 8 / 42 paths, median 0, range −155.80 to +96.27. The four consecutive blocks of 24 had mean differences **+14.64, −7.43, +5.96, +0.47**. Against the same-count reference they were −0.22, −6.71, −1.59 and −3.56. This checks seed sensitivity, not out-of-sample market performance.

## Why not just delete the trades that fail the filter?

On seed 1 in the primary setting, seven candidate buys occur at one-based bars **143, 380, 456, 503, 580, 581, 621**. On takes five, skipping 503 and 580. Off takes six, but **misses 581** because it already owns the position from 580. Both candidates would finish selling at 587. Removing one entry changes later opportunities.

For each path let **K** be the on-policy trade count. Price every qualifying candidate before checking inventory, including its actual simulated partial entry, exit retries and fees. Compute the mean net across **all compatible K-trade subsets** of that pool. A final sale at bar `j` resets the window: next signal no earlier than `j + 11`, next buy `j + 12`. On seed 1, of 21 five-element subsets, 10 contain both 580 and 581. The remaining 11 sum to 430.97986716 USDT. The filter makes 19.13750788, or **−20.04** against their 39.17998792 mean.

[study.py](study.py) counts schedules by skipping each candidate or taking it and jumping to the next compatible buy. It sums in integer 10⁻⁸ USDT, divides by the count as an exact fraction, and checks a small example by enumeration. K=0 gives one empty schedule. It checks cash sufficiency even under the K largest candidate losses. This is a **retrospective diagnostic**, not a tradable policy or a significance test. It matches the trade count, not exposure, notional, timing or drawdown. Every schedule gets equal weight within a path; every seed gets equal weight in the mean.

## Why a 4% floor is not a 4% stop

The entry rule screens the distance from the **signal close** to a six-hour low. It cannot sell at that low. A close below it submits an order for the next open, and a thin bar can leave part of the position open. The 12-bar exit is also a decision time, not a fill deadline.

This is a retrospective breakdown of the existing **filter on, 10 bp, capped** runs. Each row counts positions, not orders. `Retried` is the subset of floor exits requiring more than one sale. `>12 h` covers all exits, from first buy to final sale. Loss percentages use actual buy notional, **not** account equity; gross loss = buy cost minus all sale proceeds before fees.

| Paths | Positions | Floor exits | Retried | >12 h | Gross loss >4% | Worst gross loss | Seed / buy bar |
|---|---:|---:|---:|---:|---:|---:|---:|
| Noise 1–24 | 132 | 55 | 16 | 20 | 1 | 4.11% | 4 / 131 |
| Trend 1–24 | 100 | 64 | 11 | 9 | 1 | 4.33% | 4 / 131 |
| Shock 1–24 | 147 | 62 | 20 | 24 | 3 | 8.85% | 6 / 360 |
| Noise 25–120 | 528 | 239 | 68 | 87 | 2 | 4.50% | 100 / 44 |

**Trace the worst percentage in the shock row.** In `shock-01/reports/shock-06-10-cap-on/result.json`, find the fifth position. Bar numbers below start at one within seed 6. Bar 360 opens at 46,704.94. The buy fills 0.02130 BTC (994.815222 USDT). The floor is 46,125.32, only 1.24% away. That same bar includes the programmed shock and closes at 42,529.52. At the next open only `19 × 0.001 = 0.01900 BTC` sells. Bar 362 sells the remaining 0.00230 at 42,929.30.

```text
  0.02130 × (46,704.94 − 46,125.32)   =  12.345906  entry to floor
+ 0.02130 × (46,125.32 − 42,529.52)   =  76.590540  through floor by close
+ 0.02130 × (42,529.52 − 42,529.52)   =   0.000000  next-open gap
+ 0.00230 × (42,529.52 − 42,929.30)   =  −0.919494  retry helped here
                                         88.016952  gross loss in USDT
```

Add 1.90161349 in fees: **−89.91856549 USDT net**. The shock caused most of the loss before the first possible sale. The retry term values the remainder against that first opening price, not a claim that more could have sold there. The study always opens at the prior close; the [quick example](README.md) separately shows a nonzero gap. Neither scenario estimates how often such moves happen in a real market.

Run just that position in BYTEX, without Python or the 768-run study. The [test](Tests/SellPressureTests.cs) isolates bars 348–362 on the test clock, starting flat. It checks the three fills, the expired partial sale, the retry quantity and the net loss.

```sh
dotnet test examples/community/cxu130164-dot-sell-pressure-exhaustion/Tests -c Release --filter FullyQualifiedName~A_nearby_floor
```

## All original cells, seeds 1–24

`Cap` = 0.001 of the entire hour's volume, not observed opening depth. `None` = explicit `null`. Each row has 24 pairs. Gross, saved fees and net are the same differences as above. `+/=/-` counts signs of the net difference. Positive differences can coexist with negative absolute results.

| Path | bp | Cap | Mean net on | Gross Δ | Saved | Net Δ | Median Δ | +/=/- | Vs same count |
|---|---:|---|---:|---:|---:|---:|---:|---:|---:|
| Noise | 10 | Yes | −3.14 | +15.95 | +4.06 | +20.01 | +18.39 | 17/3/4 | +9.53 |
| Noise | 10 | None | +1.26 | +18.72 | +4.46 | +23.18 | +23.78 | 17/3/4 | +13.65 |
| Noise | 20 | Yes | −12.77 | +15.95 | +8.12 | +24.07 | +22.75 | 17/3/4 | +9.54 |
| Noise | 20 | None | −9.69 | +18.72 | +8.92 | +27.64 | +27.13 | 17/3/4 | +13.64 |
| Trend | 10 | Yes | −24.61 | +0.69 | +2.83 | +3.52 | +2.42 | 13/3/8 | −4.54 |
| Trend | 10 | None | −28.71 | +0.62 | +3.23 | +3.85 | +4.01 | 13/3/8 | −4.48 |
| Trend | 20 | Yes | −31.62 | +0.69 | +5.67 | +6.36 | +5.52 | 14/3/7 | −4.58 |
| Trend | 20 | None | −36.98 | +0.62 | +6.46 | +7.08 | +7.00 | 13/3/8 | −4.48 |
| Shock | 10 | Yes | −11.96 | +24.72 | +3.62 | +28.34 | +21.93 | 18/3/3 | +16.61 |
| Shock | 10 | None | −10.37 | +29.27 | +4.12 | +33.39 | +24.36 | 18/3/3 | +20.82 |
| Shock | 20 | Yes | −22.44 | +24.72 | +7.25 | +31.97 | +25.47 | 18/3/3 | +16.62 |
| Shock | 20 | None | −22.56 | +29.27 | +8.23 | +37.50 | +29.31 | 18/3/3 | +20.80 |

In all four trend cells the filter beats the unfiltered policy but trails the same-count reference. Doubling fees increases the apparent benefit of the filter while making its own net worse. The shock cells look better in relative terms, but all lose money on average. Scenarios reuse the same random draws: these are not 288 independent observations.

## Reproduce from the repository root

```sh
# Python reference only, no output files or Engine reports needed
python examples/community/cxu130164-dot-sell-pressure-exhaustion/study.py --reference
# Actual Engine runs and comparison to the reference
python examples/community/cxu130164-dot-sell-pressure-exhaustion/study.py
```

Same prerequisites as [the quick replay](README.md). Use `--part panel` or `--part fresh` for just one stage. `--audit PATH` rechecks a completed study directory without starting BYTEX (supply the same `--part` if applicable). The reference mode rebuilds the paired rows in memory and checks their expected hashes; only a replay or audit compares the reports themselves. All modes print the risk counts and worst trades above.

The Engine runner builds once per invocation and runs CLI configuration arrays serially. Each directory holds six disjoint windows in one catalog, `runs.json`, `cli.log` and separate Engine reports. The inclusive time bounds and all 744 marks are checked for each cold start.

* Each seed uses `Random(seed)`, 50,000 USDT initially per BTC. For 720 hours draw integer change (−150…150 bp), upper and lower wicks (0…50 bp each), then volume (5…50 BTC). Open at the prior close, round the new close half-up to cents and floor wick lengths from the open. Thin volumes force partial fills. Append 24 flat hours of 1,000 BTC each; keep trades touching that tail. In the 96-seed check, 11 on and 16 off trades finished in the tail.
* Noise adds zero drift. Trend adds alternating ±25 bp every 120 hours, positive first for even seeds. Shock subtracts another 800 bp at hours 120, 360 and 600. Dates only label simulations. Keep the same 1,000 USDT limit budget, `ohlcPath`, zero random slippage and fill seed 7 as the quick example. No spread or latency.
* `pairs.csv` and `fresh-pairs.csv` contain all 288 and 96 comparisons, including zero-trade runs. `summary.csv` and `fresh-summary.csv` aggregate them; the latter shows the whole follow-up then its four blocks. No failed subset is silently dropped. The runner pins input and pair CSV hashes, checks fee-only changes preserve executions, and compares [independent calculations](verify.py) to each order, fill, position, USDT mark and drawdown. The schedule reference is computed separately in Python; the **576 + 192** policy runs use the actual Engine.
