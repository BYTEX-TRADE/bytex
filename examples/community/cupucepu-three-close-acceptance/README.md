# Three-close auction acceptance (cupucepu)

Long-only BTCUSDT, 1-hour bars, JSON strategy document (schema 2.0).

## Idea

A single close above a range high is cheap: one strong hour can poke through
the ceiling and fail. This strategy waits for **acceptance** instead — three
consecutive hourly closes above the prior 24-bar (one day) range high. Because
the range window rolls forward, each of those closes must clear a ceiling that
already includes the previous breakout bars, so the market has to keep
accepting higher prices, not just spike once. Two guards keep the entry sane:
price must be above its 200-bar EMA (with the trend, not against it) and
RSI(14) must be below 75 (not chasing an exhausted move).

## Rules

- **Entry:** market buy at the bar close when all of these hold: close above
  the prior 24-bar range high for 3 consecutive bars, close above EMA(200),
  RSI(14) < 75. One position at a time (`onlyWhenFlat`).
- **Stop:** 1 ATR(14) below the old range high — polarity: the broken ceiling
  becomes the floor, with one ATR of room for a retest.
- **Target:** 3R. Stop moves to breakeven after +1R. 72-bar (3-day) time stop.
- **Sizing:** risk 0.5% of balance per trade (`riskPercent`), capped at 25%
  of balance notional (`maxPercentOfBalance`).

Parameters (`lookback`, `acceptBars`, `rsiCap`, `stopAtr`, `riskPct`) are
document parameters and can be swept.

## Reproduce

Validate the document (same validator as CI), from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/cupucepu-three-close-acceptance/strategy.json
```

Backtest data: Binance BTCUSDT 1h klines, 2024-01-01 to 2025-12-31 UTC
(17,544 bars), public endpoint `data-api.binance.vision/api/v3/klines`.
Fetch them into `btcusdt-1h.csv` (`timestamp,open,high,low,close,volume`,
unix ms) with:

```sh
python3 - <<'PY'
import csv, json, urllib.parse, urllib.request
rows, cur, end = [], 1704067200000, 1767225600000  # 2024-01-01 .. 2026-01-01 UTC, end exclusive
while cur < end:
    q = urllib.parse.urlencode({'symbol': 'BTCUSDT', 'interval': '1h',
        'startTime': cur, 'endTime': end - 1, 'limit': 1000})
    req = urllib.request.Request('https://data-api.binance.vision/api/v3/klines?' + q,
                                 headers={'User-Agent': 'research'})
    d = json.load(urllib.request.urlopen(req, timeout=30))
    if not d: break
    rows += d; cur = d[-1][0] + 3600000
    if len(d) < 1000: break
with open('btcusdt-1h.csv', 'w', newline='') as f:
    w = csv.writer(f)
    w.writerow(['timestamp', 'open', 'high', 'low', 'close', 'volume'])
    for r in rows:
        w.writerow([r[0]] + [f'{float(x):.8f}' for x in r[1:6]])
print(len(rows), 'bars')
PY
sha256sum btcusdt-1h.csv
# c54c5a203b91848e026d96f5ce5f71de7e056d9272249e38cfe078016706ab41  btcusdt-1h.csv
```

Then import and backtest:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/cupucepu-three-close-acceptance/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/cupucepu-three-close-acceptance/backtest.json --output ./reports
```

`backtest.json` starts with 100,000 USDT, cash account. `instrument.json` is
the BTCUSDT spot definition (tick 0.01, lot step 0.00001, min notional
5 USDT, maker/taker fee 0.10%) used for the catalog; add it first, or use
`catalog fetch-instruments` where Binance is reachable. The engine writes
`reports/<run-id>/result.json`; the submitted `result.json` beside this README
is that file from the run below (engine commit a0e400c).

## Engine result (`result.json`)

| Figure | Value |
| --- | --- |
| Period | 2024-01-01 – 2025-12-31 UTC, 17,544 hourly bars |
| Starting / ending balance | 100,000 → 102,261.66 USDT (+2.26%) |
| Positions | 10 closed, 0 open (31 orders) |
| Win rate | 60% (6 winners, 4 losers) |
| Profit factor | 2.61 |
| Max drawdown | 1,328.98 USDT (1.33%) |
| Fees paid | 508.49 USDT |
| Sharpe / Sortino | 0.64 / 1.07 |

## Reference simulation (not the engine)

`reference_backtest.py` is an independent Python simulation of the same rules
on the same Binance data (entry at next bar open, stop checked before target
inside a bar, 0.10% fee per side). It exists so the idea can be checked
without building the engine; its numbers will differ in detail from an engine
run. Its output is in `reference-result.json`:

| Figure | Value |
| --- | --- |
| Period | 2024-01-01 – 2025-12-31 UTC, 17,544 hourly bars |
| Starting equity | 100,000 USDT |
| Ending equity | 102,314.05 USDT (+2.314%) |
| Trades | 10 (5 target, 5 stop, 0 time-stop) |
| Win rate | 50% |
| Profit factor | 3.11 |
| Max drawdown | 529.20 USDT (0.52% of peak) |
| By year | 2024: +1,542.60 USDT · 2025: +771.45 USDT |

Honest caveats: 10 trades in two years is a small sample, and the parameter
set was chosen after a sweep over lookback / acceptance bars / target / RSI
cap / stop buffer on this same data (42 of 720 combinations were positive in
both years; the two-close variant lost money). Treat the figures as evidence
the rules are coherent and selective, not as a promised return.
