# Volume-climax failed-auction reclaim (2021108835)

Long-only, BTC-USDT spot on OKX, 1-hour bars, JSON strategy document (schema 2.0).
No C# and no plugin needed.

## Idea

Most dip-buying rules buy *into* a falling knife: the stretch condition and the
entry trigger fire on the same bar. This strategy separates the two events.

1. **Capitulation setup (arms a latch, does not buy).** The close is more than
   3% below EMA50 (`ind.distance`, percent) **and** the bar's volume is a
   climax: z-score of volume over 50 bars above 3 (`ind.zscore` on
   `bars:volume`). Together they say "forced selling, far from the mean" —
   a failed auction below value, not an ordinary pullback.
2. **24-bar expiry.** `flow.latch` stays armed for 24 bars after the last
   setup bar (`cond.time.afterBars` resets it). If price does not reclaim
   within a day, the setup is stale and is discarded.
3. **Reclaim trigger.** Entry only when the close crosses back above EMA9
   (`cond.cross`, bar-close confirmed) while RSI(14) is between 35 and 65 —
   momentum has turned, but the bounce is not already overbought.
4. **Risk gates.** `risk.cooldown` blocks re-entry for 24 bars after a losing
   close; `risk.dailyLoss` blocks entries after a 2%-of-balance realised loss
   in a UTC day.

## Risk rules

- Sizing: `riskPercent` 0.5% of balance per trade, capped at 25% of balance
  notional (`maxPercentOfBalance`), `onlyWhenFlat` — one position at a time.
- Stop: 48-bar range low minus 0.5×ATR(14) (`risk.exit`, level anchor). The
  same range low is wired to the order's `stop` input, so risk-percent sizing
  measures the distance the stop actually uses.
- Target: 2R. Trail: stop moves to breakeven after 1R, never loosens.
- Time stop: 72 bars (3 days). A mean-reversion trade that has not worked in
  three days is closed at market.
- Long only, spot, no leverage, no shorting.

## Data and reproduction

Engine commit used: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (main,
2026-12-22). .NET SDK 10.0.405.

Market data is real OKX public history, no account or API key:
BTC-USDT, 1H, closed bars only, 2024-01-01T00:00Z to 2026-11-30T23:00Z,
25,560 bars. The CSV I imported has SHA-256
`173788ad371d5f378f627b2c553eec91281f62db74e6d74184a5d21aa657499e`
(columns `timestamp,open,high,low,close,volume`, timestamp = bar open,
unix ms). Rebuild it from the public endpoint (closed window, so the same
bars come back):

```python
import urllib.request, json, time, csv
START, END = 1704067200000, 1796083200000  # 2024-01-01 .. 2026-12-01 UTC
rows, after = {}, END
while after > START:
    url = ("https://www.okx.com/api/v5/market/history-candles"
           f"?instId=BTC-USDT&bar=1H&limit=100&after={after}")
    req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-backtest"})
    with urllib.request.urlopen(req, timeout=30) as r:
        data = json.load(r).get("data") or []
    if not data:
        break
    for row in data:
        ts = int(row[0])
        if START <= ts < END and row[8] == "1":  # closed bars only
            rows[ts] = row
    after = min(int(r[0]) for r in data)
    time.sleep(0.12)
with open("okx-btc-usdt-1h.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in sorted(rows.values(), key=lambda r: int(r[0])):
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
```

Then, from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/2021108835-climax-reclaim/strategy.json

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog-climax-reclaim --venue OKX --quote USDT

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-climax-reclaim --file okx-btc-usdt-1h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/2021108835-climax-reclaim/strategy.json \
  --catalog ./catalog-climax-reclaim

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/2021108835-climax-reclaim/backtest.json
```

Validation result on my run: `valid (0 warnings)`, with and without the
catalog. The report lands in
`reports-climax-reclaim/2021108835-climax-reclaim/result.json`; the submitted
`result.json` is that file. (Its SHA-256 differs between runs because it
carries run timestamps; every figure below reproduced exactly on a second
run.)

## Backtest configuration

`backtest.json`: OKX simulated venue, netting, cash account, starting balance
100,000 USDT, `barExecution: ohlcPath`, `probSlippage: 0`,
`fillModelSeed: 42`, `closePositionsAtEnd: true`. Fees are the instrument's
stored maker/taker rates from the fetched OKX instrument definitions (no fee
override). No parameter overrides — the document defaults are the run.

## Result (USDT)

| Figure | Value |
|---|---|
| Period | 2024-01-01 → 2026-11-30 (25,560 hourly bars) |
| Orders / positions | 188 / 55 (55 closed, 0 open) |
| Win rate | 47.3% (26 winners, 29 losers) |
| Ending balance | 101,158.86 (start 100,000) |
| PnL | +1,158.86 (+1.16%), all realised |
| Fees paid | 1,915.88 |
| Max drawdown | 4,752.04 (4.54%) |
| Sharpe / Sortino | 0.12 / 0.18 |
| Profit factor | 1.08 |
| Expectancy | +21.07 per position |

## Honest limits

- This is a thin edge, not a money printer: +1.16% over 35 months with a
  4.54% drawdown, and fees ate more than the gross profit. Neighbouring
  thresholds on the same data are slightly negative (stretch 3% / vol-z 2.5:
  −1.50%, 62 positions; stretch 2.5% / vol-z 3: −2.13%, 74 positions;
  stretch 3.5% / vol-z 3: −0.99%, 43 positions), so treat the headline number
  as "roughly breakeven with controlled drawdown", not as proof of alpha.
  The 3% / 3 thresholds are round capitulation levels, not a fitted optimum.
- One instrument, one venue, spot long-only. Nothing here says it transfers
  to other pairs or to a bear market that keeps making new lows.
- Bar backtest with `probSlippage: 0`: real fills on a climax bar will be
  worse. The 25%-of-balance notional cap and 0.5% risk sizing are there
  because of that, not in spite of it.

## AI disclosure

Prepared with AI assistance (strategy design, document authoring, data fetch
script, this README). The validation and backtest above were executed on the
commit named, against the data described, and the figures are copied from
that run's `result.json` — rerunning the commands reproduces them.
