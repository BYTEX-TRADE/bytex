# Volatility-gated EMA pullback

Long-only trend-pullback strategy for BTCUSDT on hourly candles, written as an
Engine version 2 strategy document (`strategy.json`). It is an original
combination built for this submission: a trend filter, a pullback-reclaim
trigger, an RSI band and an ATR volatility gate must all agree before it buys.

> Disclosure: this entry was prepared with AI assistance and reviewed against
> the repository's document guide and node catalog. The backtest figures below
> are the Engine's own output, reported as-is — they are negative.

## Rules

- **Market / timeframe:** BTCUSDT spot (SIM venue definition), 1-hour candles.
- **Trend filter:** EMA50 > EMA200. Long only; no short side.
- **Entry trigger:** the close crosses back above EMA20 (pullback reclaim),
  confirmed at the bar close.
- **RSI band:** RSI14 between 45 and 65 inclusive, avoiding overextended
  entries.
- **Volatility gate:** ATR14 between 0.3% and 2.5% of the close. Outside that
  band the market is judged too quiet or too wild and no trade is taken.
- **Cooldown:** 24 bars after every closed position before the next entry.
- **Exit:** protective stop 1.5×ATR14 from the fill, target 1.6667R
  (= 2.5×ATR at the default stop), 48-bar time stop.
- **Sizing / risk:** `riskPercent` 0.5% of balance risked to the stop,
  estimated notional capped at 25% of balance, one position at a time
  (`onlyWhenFlat`). All values above are document parameters and can be
  overridden in the backtest configuration.

## Data

Real BTCUSDT hourly klines from Binance's public data API
(`https://data-api.binance.vision/api/v3/klines`, no key required),
2024-01-01 00:00 UTC to 2025-12-31 23:00 UTC, 17,544 bars. The CSV used for
the reported run (columns `timestamp,open,high,low,close,volume`, unix-ms
timestamps) has SHA-256:

```
c54c5a203b91848e026d96f5ce5f71de7e056d9272249e38cfe078016706ab41
```

Download it in 1,000-bar pages, for example with Python:

```python
import csv, json, urllib.request
start, end, rows = 1704067200000, 1767225600000, []
t = start
while t < end:
    url = ("https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT"
           f"&interval=1h&startTime={t}&endTime={end-1}&limit=1000")
    data = json.load(urllib.request.urlopen(url))
    if not data:
        break
    rows += data
    t = data[-1][0] + 3600000
with open("btcusdt-1h.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in rows:
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
```

The bars are imported under the repository's SIM BTCUSDT instrument
definition (price increment 0.01, size increment 0.000001, maker/taker fee
0.1% — the 0.1%-per-side fee assumption), created by the examples project's
sample-catalog command.

## Reproduce

From the repository root (Engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405):

```sh
# catalog with the SIM BTCUSDT instrument definition
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10

# import the hourly bars downloaded above
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms

# validate the document (structure + catalog checks)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/nearauto13-volatility-ema-pullback/strategy.json \
  --catalog ./catalog

# run the backtest (starting balance 100,000 USDT, no parameter overrides)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/nearauto13-volatility-ema-pullback/backtest.json \
  --output ./reports
```

Validation result for the submitted document: **valid, 0 warnings** (with and
without `--catalog`).

## Reported result (`result.json`)

Engine JSON result from the configuration above, currency USDT. Figures a
reviewer can check in `result.json`:

| Figure | Value |
| --- | ---: |
| Bars processed | 17,544 |
| Orders | 571 |
| Fills | 378 |
| Positions (all closed) | 189 |
| Win rate | 32.8% (62 winners / 127 losers) |
| Starting balance | 100,000.00 USDT |
| Final account value | 88,085.39581778 USDT |
| Realized P&L | −11,914.60418222 USDT (−11.91%) |
| Commissions paid | 8,891.34653868 USDT |
| Maximum drawdown | 13,278.50852686 USDT (13.11%) |
| Profit factor | 0.63 |

The strategy **lost money** on this window: 189 trades at 0.1% per side made
commissions the dominant cost, and the 1.67R target did not compensate for
the 32.8% win rate. Rerunning the configuration reproduced the same orders,
fills and final balance exactly. This is a backtest on historical public
data, not a claim about future performance; do not trade it live as-is.
