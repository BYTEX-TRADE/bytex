# MACD signal cross with EMA trend and ADX strength filters

A long-only momentum strategy for the Bytex engine, submitted as a version 2
strategy document (`strategy.json`). It is not a parameter tweak of the shipped
EMA-cross example: the entry trigger is the MACD line crossing its signal
line, entries are filtered by a long EMA trend filter, and exits combine the
opposite MACD cross with a protective stop / target / trailing rule.

## Idea

- **Market / input:** SIM BTC/USDT, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Entry (all must hold at a bar close):**
  1. MACD (fast 12, slow 26, signal 9) line crosses **above** its signal line
     (`cond.cross`, confirmed at bar close).
  2. The bar close is **above** the 100-period EMA trend filter, so the
     strategy only buys momentum that agrees with the longer trend.
  3. ADX (14) is at least 20, so entries are skipped while the market is
     ranging and the MACD cross is likely to be noise.
- **Exit:**
  - MACD line crosses **below** its signal line (`act.close`), or
  - `risk.exit`: protective stop 2% below the fill, target at 2R, stop trailed
    to breakeven after 1R, and a 240-bar time stop.
- **Position sizing:** fixed 0.25 BTC per entry, only when flat
  (`onlyWhenFlat`). One position at a time.
- **Risk rules:** every position carries the stop from the moment it opens;
  the stop can only tighten (breakeven trail), never widen; the time stop
  closes trades that go nowhere within 240 bars.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | The strategy document (schema 2.0). Parameters: `fast`, `slow`, `signal`, `trend`, `adxMin`, `stopPct`, `size`. |
| `backtest.json` | Runnable backtest configuration for the document (SIM cash venue, 1,000,000 USDT + 10 BTC start). |
| `result.json` | The engine's JSON result from the run below (`reports/kobayashi0309-macd-signal-trend/result.json`, copied unchanged). |

## Reproduce

Engine commit: `9a6856b11a0cf7aad80eb03e0866953200437563` (main, 2026-12-21).
Data: the engine's seeded synthetic catalog — generated locally, no download.
Generator: `TestData.RandomWalkBars`, seed 7, start price 50,000, 5,000
one-minute bars from 2025-01-01T00:00:00Z.

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/kobayashi0309-macd-signal-trend/strategy.json
# → "MACD signal cross with EMA trend and ADX strength filters: valid (0 warnings)"

dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/kobayashi0309-macd-signal-trend/catalog 5000

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/kobayashi0309-macd-signal-trend/backtest.json --output examples/community/kobayashi0309-macd-signal-trend/reports
```

## Result (from `result.json`, USDT)

- Period: 2025-01-01T00:01:00Z → 2025-01-04T11:20:00Z, 5,000 iterations in 0.753 s
- Orders: 160 · Positions: 40 (closed 40, open 0) · Win rate 12.5% (5 winners, 35 losers)
- Start 1,000,000.00 → end **998,666.65 USDT** · Realized PnL **−1,333.35 (−0.13%)**
- Fees 1,074.10 · Max drawdown 1,333.35 (0.13%) · Profit factor 0.10 · Expectancy −33.33
- BTC balance unchanged: 10.00 → 10.00

On this seeded random-walk series the strategy loses, mostly to fees — the
same behaviour the shipped examples show on this data. The point of the entry
is that the document validates cleanly and the run reproduces exactly; the
figures above are the real output of the commands above, not estimates.

## AI disclosure

Drafted with AI assistance (Muse) and run end-to-end by the contributor's
agent on the contributor's machine; every number above is from that run.
