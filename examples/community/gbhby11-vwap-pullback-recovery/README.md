# VWAP pullback recovery

Long-only trend-pullback strategy for BTCUSDT hourly bars, written as an
Engine v2 strategy document (`strategy.json`). Prepared with AI assistance
and verified by actually building the engine and running the backtest below.

## Idea

Buying breakouts chases price; buying every dip fights the trend. This
strategy only buys a dip that is already recovering, and only inside an
established uptrend:

- **Trend filter** — ADX(14) above 20, +DI above −DI, and the close above
  the daily VWAP. All three must hold, so the market is trending up and
  price is on the strong side of the day's average traded price.
- **Entry trigger** — RSI(14) crosses back up through 45 at the bar close.
  RSI below 45 marks the pullback; the cross back up is the first evidence
  that buyers have returned, instead of catching the dip while it falls.
- **Exit** — protective stop 1.5 × ATR(14) below entry, target at 1.8R,
  stop trailed to breakeven after +1R, and a 72-bar (3-day) time stop so a
  trade that goes nowhere is closed.
- **Sizing and risk** — 10% of the free quote balance per trade, capped at
  10% (`maxPercentOfBalance`), one position at a time (`onlyWhenFlat`), and
  a 24-bar cooldown after a losing trade before the next entry.

Parameters (`adxMin`, `rsiTrigger`, `atrMult`, `sizePct`) are declared in
the document and can be swept; the reported run uses the defaults
(20 / 45 / 1.5 / 10).

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated venue), 1-hour bars,
  `bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`.
- Data: Binance public BTCUSDT 1h klines, 2026-06-01T00:00:00Z to
  2026-12-01T00:00:00Z (exclusive), 4,392 bars. Bar timestamps are the
  Binance kline open times, imported unchanged.
- Engine: BYTEX Engine 1.0.1, commit
  `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
  Ubuntu 24.04.5 LTS x86_64.
- Starting balance 100,000 USDT, no starting BTC. Fees and fills are the
  SIM venue defaults; see `backtest.json`.

Fetch the same data (public endpoint, no API key) and check it:

```python
import json, urllib.request, csv, hashlib
start, end, rows, cur = 1780272000000, 1796083200000, [], 1780272000000
while cur < end:
    url = ("https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT"
           f"&interval=1h&startTime={cur}&endTime={end-1}&limit=1000")
    data = json.load(urllib.request.urlopen(url, timeout=30))
    if not data:
        break
    rows += data
    cur = data[-1][0] + 3600000
with open("btcusdt-1h.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in rows:
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
print(len(rows), hashlib.sha256(open("btcusdt-1h.csv", "rb").read()).hexdigest())
# expected: 4392 36abfb6d051c8b80c3be84c527aef178c434817af56c0f7d55cc9c63405b44bf
```

## Reproduce

From the repository root, with the .NET 10 SDK installed:

```sh
dotnet build
# create a catalog holding the SIM BTCUSDT instrument, then import the bars
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/gbhby11-vwap-pullback-recovery/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/gbhby11-vwap-pullback-recovery/backtest.json \
  --output ./reports
```

The engine writes `reports/gbhby11-vwap-pullback-recovery/result.json`;
the submitted `result.json` is that file from the run reported here.

## Reported result (check these figures)

Period 2026-06-01T00:00:00Z → 2026-11-30T23:00:00Z, 4,392 bars, USDT:

| Figure | Value |
| --- | --- |
| Orders / fills | 33 / 22 |
| Positions | 11 closed, 0 open (4 winners, 7 losers, win rate 36.4%) |
| Final account value | 100,155.34 USDT (start 100,000 USDT) |
| Net PnL | +155.34 USDT (+0.16%), fees 220.79 USDT |
| Max drawdown | 437.03 USDT (0.44%) |
| Profit factor / Sharpe / Sortino | 1.32 / 0.51 / 0.80 |
| Average duration | about 12.9 hours |

Honest caveats: only 11 trades in six months, so this is a small sample
and the edge, if any, is not statistically established. The return is
small next to buy-and-hold moves over the same window, and most of the
gross profit was paid back in fees. This is a backtest on one instrument
and one window, not investment advice and not a promise of live results.
