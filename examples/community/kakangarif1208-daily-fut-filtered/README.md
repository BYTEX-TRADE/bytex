# Daily trend, filtered — `kakangarif1208-daily-fut-filtered`

**Author:** kakangarif1208 (GitHub) · **Track:** Community strategy · **Engine:** Bytex 1.0.1
(commit `1aa9c57`, .NET SDK 10.0.100) · **AI use disclosed:** this document, the benchmark and
the data-preparation script were authored with AI assistance (Muse); every number below comes
from an actual Engine run — nothing was tuned after seeing the results and no figure was invented.

## The idea

A daily trend-following long on BTCUSDT spot, but only when the trend is real and the day's
volume confirms it. The plain version of this crossover (SMA-20/50 + RSI) trades too often into
chop: in our own 180-day backtest of the same core idea, the unfiltered version lost, and the
filtered Signal v2 variant still lost. This entry ports the core idea plus the three
priority-1 filters from our trading playbook into one Bytex document, and ships the plain
crossover as a benchmark (`benchmark/`) on the same data so the comparison is honest.

## Rules — filtered variant (`strategy.json`)

Entry, evaluated at the daily bar close, all conditions must hold:

| # | Condition | Node |
|---|-----------|------|
| 1 | Close above SMA-20 | `cond.compare gt` on `bars:close` vs `sma20:value` |
| 2 | SMA-20 above SMA-50 | `cond.compare gt` on `sma20:value` vs `sma50:value` |
| 3 | RSI-14 in [40, 65] | two `cond.compare` (gte 40, lte 65) |
| 4 | **ADX-14 > 20** — trend filter, skip chop | `cond.compare gt` on `adx:value` |
| 5 | **Volume z-score(20) > 0.5** — volume confirmation | `ind.zscore` on `bars:volume`, `cond.compare gt 0.5` |

- **Sizing:** 1% risk per trade (`riskPercent`), market buy, only when flat.
- **Stop:** 1.5× ATR-14 below the entry (`risk.exit`, stop anchor `entry`, offset unit `atr`,
  value 1.5). The stop price used for sizing is computed as close − 1.5×ATR.
- **Target:** 2R (`risk.exit`, target unit `r`, value 2).
- **Exits:** trend break (close below SMA-20) OR RSI-14 above 70, via `act.close`.
- **No trailing stop, no time stop.**

## Rules — benchmark (`benchmark/strategy.json`)

The plain daily crossover, no filters: entry on conditions 1–3 only, fixed stop 5% and fixed
target 10% (2R), same 1% risk sizing, same trend-break/RSI exit, same data, window, balance
and fees. The comparison therefore tests the **combined package** (ATR stop + ADX gate +
volume-z gate) against the plain version — it does **not** isolate each filter on its own.

## Adaptations from the original idea (disclosed, not hidden)

1. **Long-only spot, no short leg.** The original `daily_fut` is a futures strategy with a
   short leg; this document runs on the cash/spot backtest path, so only the long side is
   expressed. The short leg is omitted, not approximated.
2. **ATR stop instead of a fixed 1.5% stop.** On the real daily data, 1.5×ATR% has min 2.71%,
   median 4.29%, max 14.04% (167 ATR bars); **0/167 bars** have 1.5×ATR% ≤ 1.5%. A fixed 1.5%
   stop sits inside normal daily noise on every bar, and a "skip if 1.5×ATR% > stop" design
   would allow zero entries. The stop is therefore 1.5×ATR from the entry, and the target is
   2R from that wider stop. The benchmark keeps the original-style fixed 5% stop / 10% target.
3. **Volume z-score instead of the exact volume rule.** The playbook rule is "signal-candle
   volume ≥ 1.5× SMA-20 volume". That cannot be expressed in the document format: wiring
   `bars:volume` into `ind.sma:bars` is rejected by the validator
   (`BLOCK PORT_TYPE_MISMATCH [volSma]: Cannot wire Quantity output bars:volume into Bars
   input volSma:bars`). The substitute is a volume z-score over 20 days > 0.5, i.e. an
   above-average volume day. The 0.5 threshold was fixed a priori as a neutral
   above-average bar; it was **not** tuned after seeing results.
4. **Thresholds were not tuned.** SMA 20/50, RSI 40–65, ADX > 20, ATR 1.5×, target 2R and
   risk 1% are the values from the original idea and the playbook, fixed before the runs.

## Data — real Binance bars, not synthetic

- **Source:** real Binance BTCUSDT 1h klines, 4,320 hourly bars (2026-06-21 → 2026-12-18),
  aggregated to daily bars by the WIB calendar date of each 1h bar's close
  (open = first hour open, high = max high, low = min low, close = last hour close,
  volume = sum of hourly volumes). Aggregation script: `build-daily.py` in this folder.
- **Catalog:** 181 daily bars, 2026-06-21 → 2026-12-18. First day (2026-06-21) has 17 hourly
  bars and the last day (2026-12-18) has 7 — both are partial days, kept as-is, exactly as
  the original aggregation did.
- **CSV:** `btcusdt-daily.csv` — SHA-256
  `7b9da5fa5cad5f6dce4e50d367693f35dd7d410649ae39407eb4ca981f454104`.
- **Venue label:** the catalog series is keyed under `SIM`
  (`bx-candle:v2/SIM/BTCUSDT/day/1/last/provider`) because the backtest engine only routes
  data through the registered SIM venue client; a `BINANCE`-keyed series receives no data
  (verified: the same run with a BINANCE key produced 0 orders). The bars themselves are
  real Binance klines; only the venue label is simulated. Instrument definition:
  `btcusdt-instrument-sim.json` (Binance spot BTCUSDT spec: 0.01 price increment, 0.00001
  size increment, 0.00010 lot size, 5 USDT min notional).
- **Fees:** 0.10% maker / 0.10% taker (standard Binance spot, no VIP discount), applied by
  the instrument definition. Commissions in `fills.csv` confirm taker 0.10% on every fill.
- **Balance:** 100,000 USDT starting balance (repo convention for community entries).

## Results — run by the Engine, reported exactly

Both runs: 181 iterations, 2026-06-21T17:00:00Z → 2026-12-18T17:00:00Z, same catalog,
same balance and fees. Re-run twice; positions identical both times (deterministic).

| | Filtered (`strategy.json`) | Plain benchmark (`benchmark/strategy.json`) |
|---|---|---|
| Orders | 8 | 28 |
| Positions (closed) | 2 | 7 |
| Win rate | 50.0% (1 W / 1 L) | 42.9% (3 W / 4 L) |
| Avg duration | 8.12 days | 3.10 days |
| PnL | **−101.56 USDT (−0.10%)** | **−662.86 USDT (−0.66%)** |
| Realised PnL | −101.56 USDT | −662.86 USDT |
| Fees paid | 88.64 USDT | 281.91 USDT |
| Max drawdown | 692.30 USDT (0.69%) | 1,436.76 USDT (1.43%) |
| Sharpe / Sortino | −0.09 / −0.12 | −0.49 / −0.64 |
| Profit factor | 0.85 | 0.70 |
| Expectancy | −50.78 USDT/trade | −94.69 USDT/trade |
| End balance | 99,898.44 USDT | 99,337.14 USDT |

Full Engine outputs are in this folder (`result.json`, `summary.txt`, `positions.csv`,
`fills.csv`, `orders.csv`) and in `benchmark/` for the plain run.

### The filtered trades (from `positions.csv`)

1. Long 2026-09-18 @ 80,940.14 → closed 2026-09-21 @ 83,253.57, **+590.74 USDT (+2.66%)**,
   3 days.
2. Long 2026-09-23 @ 85,637.28 → closed 2026-10-07 @ 83,120.74, **−692.30 USDT (−3.14%)**,
   14 days.

Both filtered trades are the same entries the plain run took on 2026-09-18 and 2026-09-23
(plain trades #5 and #6). The filters blocked the plain run's other 5 entries: they dodged
3 losers (−350.24, −388.27, −792.45 USDT) but also missed 2 winners (+625.76, +352.89 USDT).

### What the numbers actually say

- **The filtered variant lost less: −101.56 vs −662.86 USDT, a difference of +561.31 USDT
  (0.56 pp), with a smaller drawdown (0.69% vs 1.43%) and a better profit factor (0.85 vs
  0.70).** But it did so mainly by trading less (2 trades vs 7), and with only 2 filtered
  trades the sample is far too small to claim the filters work. This is a difference in
  this 181-day window, not evidence of an edge.
- **Both variants lose.** Neither is a profitable strategy on this data. The filtered
  variant's profit factor 0.85 and expectancy −50.78 USDT/trade are still negative.
- **No stop or target fired in either run.** Every position closed with ExitReason `close` —
  the trend-break/RSI exit triggered first at the daily close in all 9 positions. The
  ATR stop and the 2R target are safety nets that never engaged here; the exits were
  driven by the trend turning, not by the risk exits.
- **Context:** our own 180-day Python backtest of the same core idea (`daily_fut`, futures,
  111 trades) gave +4.37R total but −5.65R in-sample and only +$2.58 over 180 days — a
  fragile mechanical pass, not an edge. The Bytex spot port losing slightly is consistent
  with that, not a contradiction.

## Verdict

This entry is submitted as a **rigorous, honest, reproducible entry — not as a performance
claim**. Its value is the method, not the PnL: real exchange data with a checksum and a
rebuild script, a benchmark on identical data, parameters fixed before running, two
deterministic runs, and results reported exactly as the Engine produced them, losses
included. If the bar is "a strategy that makes money", this entry does not clear it and
should not be picked on that basis.

## How to reproduce

Engine commit `1aa9c57` (Release BYTEX Engine 1.0.1), .NET SDK 10.0.100 on PATH.
The entry lives at `examples/community/kakangarif1208-daily-fut-filtered/`.

```bash
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1

# 1. Validate (target: 0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kakangarif1208-daily-fut-filtered/strategy.json \
  --catalog examples/community/catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kakangarif1208-daily-fut-filtered/benchmark/strategy.json \
  --catalog examples/community/catalog

# 2. Backtest both — run from examples/community/ (the folder containing
#    this entry). backtest.json points at ./catalog and at
#    ./kakangarif1208-daily-fut-filtered/strategy.json relative to that folder.
cd examples/community
dotnet run --project ../../src/Bytex.Cli -- backtest \
  --config kakangarif1208-daily-fut-filtered/backtest.json --output ./reports
dotnet run --project ../../src/Bytex.Cli -- backtest \
  --config kakangarif1208-daily-fut-filtered/benchmark/backtest.json --output ./reports
```

To build the catalog from the archived CSV (the catalog is not part of this folder):

```bash
cd examples/community
dotnet run --project ../../src/Bytex.Cli -- catalog add-instrument \
  -p ./catalog -f kakangarif1208-daily-fut-filtered/btcusdt-instrument-sim.json
dotnet run --project ../../src/Bytex.Cli -- catalog import-csv \
  -p ./catalog -f kakangarif1208-daily-fut-filtered/btcusdt-daily.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider \
  --timestamp-format iso \
  --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume
dotnet run --project ../../src/Bytex.Cli -- catalog info -p ./catalog
# expect: 1 data set, 181 rows, 2026-06-21 17:00:00 -> 2026-12-18 17:00:00
```

`btcusdt-daily.csv` is the archived dataset (SHA-256
`7b9da5fa5cad5f6dce4e50d367693f35dd7d410649ae39407eb4ca981f454104`).
`build-daily.py` documents exactly how it was aggregated from the 4,320 real Binance
1h bars (group by WIB calendar date of the 1h-bar close, partial first/last days kept);
it reads that 1h cache from the author's local path, so re-running the aggregation
from scratch needs the original 1h cache. The CSV + checksum above is the archived
input for the backtest, and the catalog commands above reproduce the run from it.

`backtest.json` and `benchmark/backtest.json` point at `./catalog` relative to
`examples/community/` and at the two documents; `strategy.json` is the filtered entry,
`benchmark/strategy.json` is the plain benchmark.
