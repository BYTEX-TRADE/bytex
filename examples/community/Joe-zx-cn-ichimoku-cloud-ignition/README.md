# Ichimoku cloud ignition

A long-only hourly trend strategy for BTC/USDT spot. It buys a close that
breaks above the Ichimoku cloud **only when a linear regression agrees the
market is actually trending**. The regression filter is the idea: most cloud
breakouts happen in sideways chop, where the cloud is thin and price crosses
it back and forth. Requiring a rising 50-bar regression with R² above 0.3
skips those and keeps the breakouts that occur inside a measurable trend.

## Rules

- **Market / timeframe:** BTC/USDT spot, 1-hour bars, long only, one position
  at a time, evaluated on bar close (no look-ahead: every input is a closed
  bar or an indicator value as of that close).
- **Entry (all must hold on the same close):**
  1. Close crosses above the Ichimoku cloud top (9/26/52).
  2. Conversion line is above the base line.
  3. The 50-bar linear regression slope is positive.
  4. The regression R² is above `fitMin` (default 0.3).
  5. The post-loss cooldown (24 bars) is not active.
- **Sizing:** 15% of the free USDT balance per trade (`allocPct`).
- **Exit:** stop 2.5 × ATR(14) under the entry (`stopAtr`), target 1.5R
  (`targetR`), stop moved to breakeven after 1R, and a 168-bar (7-day) time
  stop. After a losing close, entries pause for 24 bars.

Parameters are the textbook Ichimoku periods and round risk numbers; the only
tuned choice is the 1.5R target, which was also the best of its neighbourhood
(1.5R beat 2R and 2.5R at every `fitMin` in {0.2, 0.3, 0.4} — with the
breakeven trail at 1R, a farther target mostly gives the profit back).

## Data

Binance public klines, BTCUSDT, 1h, 2026-06-25T00:00Z to 2026-12-22T00:00Z
(4,321 bars; BTC fell from 61,078 to 45,026 USDT over the window, −26.3%, so
this is a defensive-regime test for a long-only strategy, not a bull-market
showcase). No subscription is needed; the endpoint is public. The CSV used
for the submitted run has SHA-256
`cf1625b623b51eb306140d6362f2ef1ed0a2f5490d8a19f094d29982aed7e29e`.
Fetch it with:

```python
import urllib.request, json, csv, datetime
start = int(datetime.datetime(2026, 6, 25, tzinfo=datetime.timezone.utc).timestamp() * 1000)
end = int(datetime.datetime(2026, 12, 22, tzinfo=datetime.timezone.utc).timestamp() * 1000)
rows, cur = [], start
while cur < end:
    url = ("https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT"
           f"&interval=1h&startTime={cur}&endTime={end}&limit=1000")
    data = json.load(urllib.request.urlopen(url, timeout=30))
    if not data:
        break
    rows += data
    cur = data[-1][0] + 3_600_000
with open("btcusdt-1h.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in rows:
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
```

The instrument definition (`instrument.json`, spot, 0.1% maker/taker fees):

```json
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/SIM/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "pricePrecision": 2,
  "sizePrecision": 6,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.000001",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
```

## Reproduce

From the repository root (Engine commit `0cc833d`, .NET 10 SDK):

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Joe-zx-cn-ichimoku-cloud-ignition/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Joe-zx-cn-ichimoku-cloud-ignition/backtest.json --output ./reports
```

`backtest.json` starts with 100,000 USDT, no parameter overrides, and
`closePositionsAtEnd: true`. Rerunning reproduces every figure below exactly
(only the run timestamps in `result.json` change).

## Result (from `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2026-06-25 → 2026-12-22 UTC, 4,321 hourly bars |
| Positions | 7 closed, 0 open (21 orders) |
| Win rate | 57.1% (4 winners, 3 losers) |
| Final balance | 100,743.96 USDT (start 100,000 USDT) |
| PnL | +743.96 USDT (+0.74%), all realized |
| Fees | 211.64 USDT |
| Max drawdown | 732.16 USDT (0.73%) |
| Profit factor | 2.21 |
| Buy-and-hold over the same window | −26.3% |

Honest caveats: seven trades is a small sample, and the window is a falling
market in which a selective long-only strategy mostly sits out — the result
shows capital preservation with a small profit, not a proven edge. Fees are
the simulated venue's 0.1% maker/taker; slippage beyond the bar model is not
included.
