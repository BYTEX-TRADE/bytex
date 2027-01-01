# Cloud-edge TK cross with CMO repair

Community strategy for the Bytex DoraHacks hackathon. Long-only, BTCUSDT,
60-minute bars, JSON strategy document (schema 2.0), no C#.

> Status: validated and backtested with the actual engine on 2026-12-19
> (commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.100,
> Ubuntu 24.04.5 x86_64). `result.json` is the unchanged engine output.

## Idea

Most breakout entries pay for the first, noisiest bar through a level. This
strategy waits until three independent readings already agree, and only then
acts on a timing trigger:

1. **Regime** — the close is above the Ichimoku cloud top that applies to
   this bar (`cloudTop`, i.e. the cloud computed 26 bars ago and displaced
   forward, not the cloud just computed).
2. **Momentum repair** — CMO(14) is back above zero: over the last 14 bars
   the upward movement outweighs the downward movement. The strategy does
   not buy weakness and does not catch a fall.
3. **Timing** — the conversion line (9) crosses above the base line (26) on
   a bar close (`cond.cross`, `confirm: barClose`).

It is deliberately not a cloud-breakout strategy (the close must already be
above the cloud before the trigger), not an EMA cross, and not a mean
reversion entry.

## Risk rules

- One position at a time (`onlyWhenFlat`), long only, market entry.
- Sizing: `riskPercent` 0.75% of balance at the stop, capped at 25% of
  balance notional (`maxPercentOfBalance`).
- Stop: cloud bottom minus 0.5 × ATR(14) (`risk.exit`, anchor `level`).
- Target: 2R. Trail: to breakeven after 1R. Time stop: 240 bars (10 days).
- Cooldown: no new entry for 24 bars after a losing position closes
  (`risk.cooldown`, `afterAnyClose: false`).

## Files

| File | What |
|---|---|
| `strategy.json` | The version 2 strategy document. |
| `backtest.json` | Engine backtest configuration (100,000 USDT cash, BTCUSDT 60-minute bars from `./catalog`). |
| `result.json` | Engine output from that configuration (run 2026-12-19, unchanged). |
| `reference_check.py` | Independent Python sanity check of the entry rule on a seeded synthetic series. Not engine output; see below. |

## Reproduce

From the repository root, at engine commit
`a0e400c3438e29dd0839bca6b081491c097606b2` with the .NET 10 SDK:

```sh
# 1. Validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ong-huat-cloud-edge-cmo/strategy.json

# 2. Build the catalog. Binance public REST is region-blocked from the
#    machine used, so the instrument was added from a JSON definition
#    (pricePrecision 2, sizePrecision 6, maker/taker fee 0.001) and bars
#    imported from the Binance public archive (data.binance.vision),
#    monthly BTCUSDT 1h files 2025-01..2025-06, converted to one CSV
#    (timestamp,open,high,low,close,volume; unix_ms), 4,344 bars,
#    SHA-256 3b759142505a326779bdde81d9497ea53b13866ea4f30c7a2e742c49c8335587.
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h-2025H1.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms

# 3. Backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ong-huat-cloud-edge-cmo/backtest.json \
  --output ./reports
```

The engine writes `reports/<run-id>/result.json`; that file is submitted
unchanged as `result.json` beside this README. Rerunning must reproduce the
figures below exactly (the engine is deterministic).

## Result

Real engine run, 2025-01-01T00:00Z to 2025-06-30T23:00Z, 4,344 hourly
bars, starting balance 100,000 USDT, fees 0.1% maker/taker:

```text
Orders:      70   Positions: 22 (closed 22, open 0)
Win rate:    31.8 %   Winners: 7   Losers: 15   Avg duration: 3.05:05:27
[USDT] start 100,000.00  end 100,149.08  pnl 149.08 (0.15%)  fees 1,040.43
       max drawdown 3,298.18 (3.19%)  sharpe 0.07  profit factor 1.03  expectancy 6.78
```

Validation: `documents validate` with the catalog — valid, 0 warnings.
A near-breakeven result, reported as-is; the point of the entry is a
checkable rule, not a dressed-up curve. Figures to check in
`result.json`: totalOrders 70, totalPositions 22, endingBalance
100149.08251566 USDT.

## Independent reference check (not the engine)

`reference_check.py` re-implements only the entry rule in plain Python on a
deterministic synthetic series (seed 20261219, 4,000 bars) to confirm the
rule can fire and that the cloud used is the displaced one, so no future bar
leaks into a signal:

```text
bars=4000 seed=20261219 signals=42
first_signal_bars=[168, 457, 825, 888, 938, 997, 1029, 1218, 1221, 1226]
OK: rule fires, cloud is displaced (no future bars used)
```

These are signal counts on synthetic data, not performance figures.

## AI disclosure

AI tools were used to design the strategy document and write this README and
the reference check. Validation and backtest were run for real on
2026-12-19; nothing in the result section is estimated.
