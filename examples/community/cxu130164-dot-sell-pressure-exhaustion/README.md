# Sell-pressure exhaustion: better entries or fewer fees?

**BTC/USDT spot · hourly · long-only C# backtest.** Buy a recovery only if the down candles have at least as much volume as before but move price at most half as far per BTC. Does that extra filter pick better trades, or just make fewer of them?

On 96 fresh synthetic noise paths the filter **saved 3.96 USDT in fees but gave up 0.55 before fees** on average. Both versions lost money. At the same trade count the filter trailed the mean feasible schedule by 3.02 USDT. The [paired study](STUDY.md) explains why the first 24 seeds looked much better and shows how a trade with the floor just 1.24% away lost 8.85% before fees in a separate shock scenario. These are simulator experiments, not evidence of a market edge.

## Reproduce

From the repository root. Use `python3` or `py -3` if needed. Keep assertions enabled. No pip packages, exchange access or downloads of market data.

**Read-only check, Python alone.** [verify.py](verify.py) regenerates the two tapes, checks the submitted [result.json](result.json) against the base tape and calculates the two controls in memory. To also check the study, `--reference` recomputes all 384 pairs from the seeds and compares their CSV fingerprints. These commands neither run the Engine nor prove the plugin builds. Tested with CPython 3.12.15 and 3.14.7.

```sh
python examples/community/cxu130164-dot-sell-pressure-exhaustion/verify.py
python examples/community/cxu130164-dot-sell-pressure-exhaustion/study.py --reference
```

**Actual BYTEX replays.** Allow NuGet restore. Reference environment: .NET SDK 10.0.405, CPython 3.14.7, BYTEX 1.0.3 at `3019939dab7045b6fc9102ba1a93f1e6407f760e`.

```sh
# Quick: three short replays, including the submitted Engine report
python examples/community/cxu130164-dot-sell-pressure-exhaustion/replay.py
# Optional: separate seed study, no hand-built trades (serial, several minutes)
python examples/community/cxu130164-dot-sell-pressure-exhaustion/study.py
```

Each replay checks input fingerprints **before** building, then builds the plugin, runs 34 tests and prints a fresh directory under the ignored `data/` tree. Neither overwrites the submitted report. If the generator check fails, try the reference Python version rather than updating the hashes.

[replay.py](replay.py) runs these build and test commands, then copies only `Plugin/bin/Release/net10.0/SellPressureExhaustion.dll` into the temporary `plugins/` folder:

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/cxu130164-dot-sell-pressure-exhaustion/Plugin -c Release
dotnet test examples/community/cxu130164-dot-sell-pressure-exhaustion/Tests -c Release
```

The runner executes `dotnet <bytex.dll> --plugins <plugins> backtest --config <backtest.json> --output reports` **from each generated tape directory**, where `./catalog` resolves. The main output is `base/reports/pressure-pair/result.json`. The shifted run uses the same config; the uncapped run reuses the base catalog and sets only `barVolumeShare` to `null`.

## Trading rule

Use two consecutive six-hour blocks of completed last-price candles. In each, count only red candles (`open > close`, positive volume) for `V = sum(BTC volume)` and `D = sum((open − close) / open)`. `D/V` measures summed fractional red bodies per BTC. It is neither a volume-weighted price nor signed sell flow.

1. Require at least two qualifying red candles per block and a first-block close at least 1% below its first open.
2. Require `V₂ ≥ V₁`, `D₂/V₂ ≤ ½ × D₁/V₁`, and a final close strictly above the first block's close. The idea is to wait for price to recover while the down candles show less movement per unit of volume.
3. Freeze the lowest low of **all six** second-block candles. Reject the trade if that floor is more than 4% below the signal close. This is a filter, not a maximum loss.

Use a dedicated flat SIM cash account with 10,000 USDT. The plugin refuses non-backtest runtimes. One long at a time. Bid only at the next simulated open: round `close × 1.005` down to a 0.01 USDT tick, then round `1,000 USDT / limit` down to a 0.00001 BTC lot. Check the 5 USDT order minimum at that limit. The budget excludes fees; unfilled entry quantity expires. Missing the next hour cancels the entry by simulation-clock alert. Gaps clear the signal window; a zero-volume observation is still a bar.

Exit on a gap while invested, a close strictly below the floor, or the 12th held bar, in that priority order. The entry bar counts. Sell only this strategy's remaining quantity with a reduce-only market-to-limit order at the next available opening. Retry empty or partial exits, keeping the original reason. Neither the floor nor the time stop guarantees a fill. After an exit fill, the exit bar starts a new window. The Engine's separate end-of-run flattening is enabled but none of these trades needed it.

## Quick replay: check the first trade by hand

The first block falls from 50,000 to 49,500. The second closes at 50,000 with a floor of 49,525. In the base run, `0.015 / 300 = ½ × (0.02 / 200)`, exactly on the entry boundary. Move **0.00001 BTC** from red bar 8 to flat bar 9: the denominator becomes 299.99999, still above 200, but the ratio now fails. All prices and six-hour total volumes stay the same.

The base order requests **0.01990 BTC** at a 50,250 limit. Bar 13 opens at 50,000; the simulator allows only `10 BTC × 0.001 = 0.01000 BTC`. The remaining 0.00990 expires. An `expired` order with nonzero `filledQuantity` still leaves inventory. The first two `fills` in the saved report show what happened to it:

| Where the first loss came from | USDT |
|---|---:|
| Entry to frozen floor: 0.01 × (50,000 − 49,525) | 4.750 |
| Close below that floor: 0.01 × (49,525 − 49,400) | 1.250 |
| Gap to the next open: 0.01 × (49,400 − 49,100) | 3.000 |
| Commissions: 0.500 + 0.491 | 0.991 |

Only the entry and exit are fills. The position nets **−9.991 USDT**. Without the volume cap it nets **−19.88209 USDT**. The other seven trades agree across all three runs.

## Quick results and limits

| Synthetic run | Fills | Closed (W/L) | Fees (USDT) | Net (USDT) | Final cash (USDT) | Max drawdown (USDT / %) |
|---|---:|---:|---:|---:|---:|---:|
| Base, saved result | 16 | 8 (3/5) | 14.94490484 | +2.72939796 | 10,002.72939796 | 57.78013315 / 0.57690193% |
| One lot shifted | 14 | 7 (3/4) | 13.95390484 | +12.72039796 | 10,012.72039796 | 57.78013315 / 0.57632702% |
| Base, uncapped | 16 | 8 (3/5) | 15.92599484 | −7.16169204 | 9,992.83830796 | 57.78013315 / 0.57747223% |

[sample.py](sample.py) generates 1,490 synthetic hours from 2025-01-01 00:00 UTC: 14 designed bars, 12 flat hours, 1,440 random-walk steps (`Random(20270106)`, ±150 bp changes, 0–50 bp wicks, 100–500 BTC), then 24 flat hours. Dates are simulation labels. Each event is stamped at the hour's **end**, including a fill priced at that bar's **open**. Fees are 0.10% per fill; `ohlcPath`, fill seed 7, zero random slippage. The whole hour's volume is unknown at the open. The cap is a simulator assumption, **not** observed depth. Hourly marks can miss intrabar drawdowns; neither spread nor latency is modeled.

The verifier scans with exact fractions and independently rebuilds orders, fills, eight-place fees, exits and all 1,490 USDT marks per run. After an Engine replay it also compares the whole base report except `runStarted`, `runFinished` and `elapsedSeconds`. Recheck those three saved runs with `python examples/community/cxu130164-dot-sell-pressure-exhaustion/verify.py PATH_TO_REPLAY_DIRECTORY`. This reference is specific to the supplied inputs. The [Engine tests](Tests/SellPressureTests.cs) also exercise gaps, price/size boundaries, partial entries, exit retries, priority, the single-filter control and another strategy's inventory.
