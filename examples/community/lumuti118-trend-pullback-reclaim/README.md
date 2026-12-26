# Trend pullback reclaim — community strategy (lumuti118)

Long-only pullback entry inside an established uptrend, as a Bytex strategy
document (schema 2.0). Built for the Bytex Open-Source Trading Engine
Hackathon, Community strategy track.

## Idea

Trend-following entries often buy the most extended bar of a move. This
strategy waits for the opposite moment: price pulls back toward its short
trend line and then *reclaims* it, while the long trend is still up and
momentum is not yet overbought. The entry is the reclaim, not the breakout.

- **Market / timeframe:** BTCUSDT, 60-minute candles (`SIM` in the document so
  it runs on a local catalog; retarget the one `marketKey` to a live venue).
- **Entry (all must hold at bar close):**
  1. Close crosses above EMA(20) — the pullback reclaim.
  2. Close above EMA(100) — long trend filter, long-only.
  3. RSI(14) < 65 — refuse to chase an already-hot move.
- **Exit (`risk.exit`):** stop under the prior 20-bar range low
  (`excludeCurrent`, so the entry bar cannot move its own stop) minus
  0.5×ATR(14); target 2R; stop moves to breakeven after +1R; 120-bar
  (≈5 day) time stop.
- **Sizing / risk rules:** `riskPercent` 0.5% of balance risked to the stop,
  hard-capped by `maxPercentOfBalance` 25 so a very tight stop cannot produce
  an oversized position (the cap binds on roughly half of simulator trades:
  median stop distance ≈2% of price, so 0.5% risk ≈ 25% notional). One
  position at a time (`onlyWhenFlat` + entry/manage phases). No averaging
  down, no martingale, no leverage assumption. Document parameter ranges are
  fenced so the UI cannot invert the trend filter (EMA fast ≤50 < trend ≥50
  at the boundary) or raise risk above 2% per trade.

## Files

| File | What |
| --- | --- |
| `strategy.json` | The strategy document. |
| `backtest.json` | Engine backtest configuration (SIM, 100,000 USDT start, 60-minute bars from `./catalog`). |
| `result.json` | Engine result for that config (commit 0cc833dadc17). |
| `backtester.py` / `test_backtester.py` | Stdlib-only Python reference simulator mirroring the same rules, 26 unit tests. A cross-check of the logic, **not** the engine. |
| `validate_local.py` | Offline pre-submit gate: JSON references, $param ranges, strategy↔backtest consistency, and strategy↔simulator mirror drift. **Not** a substitute for the engine's `documents validate`. |
| `simulator-result.json` | Reference-simulator output on synthetic data (see honesty note). |
| `data/sample_btcusdt_synthetic.csv` | The synthetic bars the simulator used (seed 20261226). |

## Reproduce

Engine (from the repository root, .NET 10.0.405; engine commit
0cc833dadc17d5e616a2109f1c7f184541184ab8):

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lumuti118-trend-pullback-reclaim/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
# import the synthetic hourly bars (data/sample_btcusdt_synthetic.csv, ts in
# unix seconds; convert to unix_ms with header timestamp,open,high,low,close,volume):
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file bars60.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lumuti118-trend-pullback-reclaim/backtest.json \
  --output ./reports
```

Reference simulator (no dependencies, deterministic):

```sh
python3 validate_local.py       # offline consistency gate
python3 -m unittest -v          # 26 tests
python3 backtester.py           # writes simulator-result.json (~10 s: sensitivity + 20 extra seeds)
python3 backtester.py --csv data/sample_btcusdt_synthetic.csv
```

## Honesty note on the numbers

`simulator-result.json` is from the Python reference simulator on
**synthetic** regime-switching hourly bars (20,000 bars, seed 20261226,
0.10% fee per side, 2 bps slippage). It proves the rules execute and shows
regime behaviour; it is not a claim about live BTCUSDT, and the synthetic
PnL is not the headline. Engine result (`result.json`, same synthetic data): 619 orders, 205 closed
positions, win rate 38.5%, final balance 130,250.24 USDT from 100,000,
max drawdown 11,401.42 USDT (10.88%), fees 9,968.66 USDT, profit factor
1.59. `documents validate` (with and without `--catalog`): valid,
0 warnings.

Execution model (conservative, stated so it can be challenged): signal at
bar close fills at the **next bar's open** (+slippage), never the signal
bar's own close; an order whose next open is already at/below its stop is
skipped; a bar gapping through the stop fills at that bar's open, not at
the stop; a gap through the target still fills only at the target; stop is
checked before target inside a bar; breakeven armed intrabar applies from
the next bar; no re-entry signal on the exit bar. The engine result differs from the simulator (205 vs 222 trades), so its
fill model is not identical; both are reported, neither is hidden.

Simulator summary (synthetic, seed 20261226): 222 trades, win rate 33.3%,
profit factor 1.39, expectancy +0.12R/trade (median −0.13R — a
many-small-losses, few-large-wins profile), max drawdown 11.2% of peak
equity, worst run 18 consecutive losses, exposure 36% of bars, fees 9.5%
of starting equity over the run, exits: 92 stop / 71 target / 55
breakeven / 4 time. Two of four contiguous quarters of the sample lose
money (Q1 −2,389, Q3 −7,075 USDT on 100k start) — the edge, such as it is,
is regime-dependent, not steady.

Robustness, all in `simulator-result.json`: 20 further synthetic seeds
(1000–1019) are all PnL-positive (median +40.9%, profit factor median
1.87, max drawdown median 7.7% of peak) — note the headline seed is near
the *worst* of the 21, not cherry-picked. All 16 one-at-a-time parameter
perturbations stay positive (EMA 15/25, trend EMA 50/200, RSI cap 55/60,
target 1.5R/2.5R, no-breakeven, stop buffer 0/1 ATR, 60-bar time stop,
fees 0.05–0.20%/side, 10 bps slippage, 1% risk). Several variants score
*higher* on this synthetic data (e.g. no-breakeven, 1-ATR buffer); the
submitted parameters are deliberately the round conventional values, not
the synthetic optimum — tuning to invented data would be overfitting.

Known limitations: the synthetic generator's drift regimes make buy-and-hold
return +503% over the sample, so the price path is unrealistic and the
strategy (36% exposure, 25% notional cap) naturally trails it; synthetic
bars are continuous (open = prior close), so gap handling is exercised
only by hand-crafted unit tests, not by the headline run; RSI cap 65 is
barely binding (cap 70 changes nothing — the reclaim entry rarely prints
RSI above 65); fees are the largest single drag (at 0.20%/side profit
factor falls to 1.15). A real-data CSV can be dropped in with `--csv`
(columns `ts,open,high,low,close,volume`, strictly increasing `ts`,
validated on load) — that, plus the engine `result.json`, is the evidence
that matters.

Drafted with AI assistance; the simulator, validator and tests were run by
the author.
