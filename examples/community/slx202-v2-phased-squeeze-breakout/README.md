# Phased Squeeze Breakout

Binance Spot · SOLUSDT · hourly · 2025 UTC · [JSON V2](strategy.json)

Can a market that has stopped moving far **between** hours still be noisy **within** the hour? The entry compares the dispersion of typical prices with the slower scale of hourly true ranges. It gives the first expansion a short life. A downside escape uses up the setup even if the market subsequently rebounds.

[This run](result.json) gained **585.47699311 USDT** on 100,000 USDT. Five target exits paid for 21 stop exits by a narrow margin. The first trade alone earned more than the entire year.

## Four phases, one position

The [cash replay](backtest.json) evaluates completed hours, with no overrides. Let C, H and L denote the last close, high and low. A is Wilder ATR(48). B is the full width of Bollinger(16, 2) divided by A. Engine 1.0.1 updates these bands with **(H + L + C) / 3**, so the numerator is four population standard deviations of typical price. The Donchian bounds use the prior 12 highs and lows and exclude the current candle.

| Phase | Decision at each close |
| --- | --- |
| `scan` | `compressed` needs four consecutive B ≤ 2.8 readings. A wider reading resets the count. The first possible reading requires 48 bars. |
| `armed` | For the next eight closes, buy only if flat, B ≥ 3.1, C exceeds the prior upper bound and H − C ≤ (H − L) / 4. A close below the prior lower bound invalidates the setup. Expiry also sends it to cooldown. The entry transition has priority on hour eight. |
| `manage` | Inspect the position on each subsequent close. While long, tighten the stop to C − 2.5A if higher. On the 36th consecutive open observation, cancel the exits and then close at market. The first flat observation in this phase starts cooldown. |
| `cooldown` | Count six fresh flat closes, then return to `scan`. Quiet bars during cooldown earn no credit. |

Each `cond.holdFor` belongs to a phase and resets on exit. The rolling indicators keep updating throughout. In particular, the one-bar `settled` check lives in `manage` so the **flat reading on the entry frame** cannot immediately send a new trade back to cash. The gap between 2.8 and 3.1 demands renewed dispersion. A quiet high alone cannot trigger a purchase.

An `act.bracket` sends a market buy with a contingent stop-market at C − 2A and a limit at C + 7A. Both levels are fixed from the signal before tick rounding. Only the stop can subsequently move. One child filling cancels the other. The time exit wires `act.cancel:done` into `act.close`. Sizing targets 15% of free USDT, capped at 20,000 USDT at the **signal close**. Neither the fill price nor fees are capped. The configurable counts are `quietBars`, `watchBars`, `lifeBars` and `cooldownBars`. `allocationPct` changes the cash fraction.

**First trade.** On January 17 at 13:00 UTC, the sixth eligible close was 220.33 against a prior high of 219.70. B was 4.012 and A was 2.65624. The initial stop and target rounded to 215.02 and 238.92. The buy of 68.079 SOL was estimated at 14,999.84607000 USDT and filled at 220.38 for 15,003.25002000 before fees. The canceled stop row shows its final trigger of 227.92. The target filled 20 hours later.

## Results and attribution

| Measure from `result.json` | Result |
| --- | ---: |
| USDT ending balance, zero SOL | 100,585.47699311 |
| Realized and total P&L | +585.47699311 USDT |
| Return | +0.585477% |
| Maximum hourly equity drawdown | 2,108.21259290 USDT (2.079527%) |
| Commissions included | 875.05899689 USDT |
| Orders / fills / cancellations | 90 / 58 / 32 |
| Closed positions / winners / losers | 29 / 10 / 19 |
| Open positions / rejected or denied orders / strategy faults | 0 / 0 / 0 |

Replaying the phase tests against the CSV and using the reported closes to time the return to cash gave 278 armed windows. Of those, 113 broke down first, 136 expired and 29 produced entries, including two on the very last eligible hour. Positions occupied 516 hours. Grouping `positions.realizedPnl` by `exitReason` gives +5,308.56598262 USDT from five targets, −5,242.55087785 from 21 stops and +519.46188834 from three 36-hour exits.

Sales less purchases at execution prices were +1,460.53599000 USDT. Five maker fills cost 80.45097065 and 53 taker fills cost 794.60802624, both at 10 bp. Summing `filledQuantity × slippage` on market orders gives 524.51532 USDT on entries and 223.11280 on time exits. These costs are **already in the prices**. The stop fills matched their triggers here.

## What can go wrong

- **Concentration.** Subtracting the first position's +1,230.91597530 USDT from reported P&L leaves −645.43898219. This is a contribution check with other trades held fixed. It does not re-size subsequent trades. One year and 29 trades give little evidence of robustness.
- **False releases.** A single violent hour can expand B while buying near the high exhausts demand. The initial loss distance is wider relative to a worse market fill. A gap can skip the stop. Waiting for a fresh setup also misses fast recoveries.
- **Intrabar ambiguity.** The venue walks open, nearer extreme, farther extreme, close. Re-running with `barExecution` set separately to `lowFirst` and `highFirst` gave the same ending balance and position count. Neither path measures queue depth. Limit-touch probability is 1, the default bar-volume share is 10%, latency and random slippage are zero, and the seed is 2025. The Engine still prices market buys halfway from the close to the high and sells halfway toward the low, rounded to the tick. Real fees, spread and execution delays can erase this result.

## Reproduce the run

Use the checkout containing this directory on BYTEX Engine **1.0.1** ([1aa9c579c9d94f5d4a79498b785a7e7b9a20720d](https://github.com/BYTEX-TRADE/bytex/commit/1aa9c579c9d94f5d4a79498b785a7e7b9a20720d)). Run the Bash blocks in order from the repository root with the .NET 10 SDK and Python 3. Use a fresh checkout or an empty `./catalog` and fresh output directories. All relative paths are rooted here.

### Market data

Fetch [Binance Spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints) from the [public market data host](https://developers.binance.com/docs/binance-spot-api-docs/faqs/market_data_only). The script checks the open and inclusive close of each UTC hour in 2025. It timestamps the completed bar at **open + 3,600,000 ms** and preserves the five OHLCV strings. SHA-256 covers the entire ASCII CSV including its header, CRLFs and final newline. Each input has 8,760 bars, from 2025-01-01 01:00 through 2026-01-01 00:00 UTC inclusive. The configuration uses Unix nanoseconds for these same boundaries.

```bash
set -euo pipefail
python3 - <<'PY'
import csv
import hashlib
import json
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import urlopen

start, end, hour = 1735689600000, 1767225600000, 3600000
endpoint = "https://data-api.binance.vision/api/v3/klines"
expected = {
    "SOLUSDT": "9c80938347f6aeb21829ef8835b7ad1d4bdc5f62da2a6cd2f9441b768fbcaa4c",
}

for symbol, digest in expected.items():
    rows = []
    cursor = start
    while cursor < end:
        query = urlencode(dict(symbol=symbol, interval="1h", startTime=cursor,
                               endTime=end - 1, limit=1000))
        with urlopen(endpoint + "?" + query, timeout=60) as response:
            page = json.load(response)
        if not page or page[0][0] != cursor:
            raise ValueError(f"Missing {symbol} at {cursor}")
        for k in page:
            if k[0] != cursor or k[6] != cursor + hour - 1:
                raise ValueError(f"Unexpected candle at {cursor}")
            cursor += hour
            rows.append([cursor, *k[1:6]])
    if cursor != end or len(rows) != 8760:
        raise ValueError("Incomplete year")
    path = Path(symbol + "-2025-1h.csv")
    with path.open("w", encoding="ascii", newline="") as f:
        writer = csv.writer(f, lineterminator="\r\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(rows)
    actual = hashlib.sha256(path.read_bytes()).hexdigest()
    print(path, actual)
    if actual != digest:
        raise ValueError("Check input revision and formatting")
PY
```

### Instrument and replay

The following fixed simulation rules use a 0.01 USDT tick, 0.001 SOL lot, 5 USDT minimum and a 0.1% fee on each side. The metadata timestamps are fixed at the start of the sample. There is no dependency on today’s exchange filters.

```bash
cat > SOLUSDT.json <<'JSON'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/SOLUSDT",
  "rawSymbol": "SOLUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "baseCurrency": "SOL",
  "quoteCurrency": "USDT",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 3,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.001",
  "multiplier": "1",
  "lotSize": "0.001",
  "minQuantity": "0.001",
  "minNotional": "5.00000000 USDT",
  "marginInit": 0,
  "marginMaint": 0,
  "marginSource": "notMargined",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 1735689600000000000,
  "createdTime": 1735689600000000000
}
JSON

example=examples/community/slx202-v2-phased-squeeze-breakout
dotnet restore src/Bytex.Cli
bytex() { dotnet run --project src/Bytex.Cli --no-restore -- "$@"; }

bytex catalog add-instrument --path ./catalog --file SOLUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file SOLUSDT-2025-1h.csv \
  --instrument bx-market:v2/BINANCE/SOLUSDT --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/1/last/provider
bytex documents validate --document "$example/strategy.json"
bytex documents validate --document "$example/strategy.json" --catalog ./catalog
bytex backtest --config "$example/backtest.json" --output ./reports
bytex backtest --config "$example/backtest.json" --output ./repeat
```

### Compare the evidence

Both validations should show zero warnings. `INFO CONTEXT_SKIPPED` is expected on the first call. Compare raw bytes after deleting only the three top-level wall-clock lines. The two local results must match exactly. The additional pinned digest uses LF for portability between checkouts. No JSON is re-serialized or sorted.

```bash
python3 - <<'PY'
import hashlib
import re
from pathlib import Path

run = "slx202-v2-phased-squeeze-breakout"

def stable(directory):
    raw = (Path(directory) / run / "result.json").read_bytes()
    kept, n = re.subn(rb'^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]*\r?\n',
                      b"", raw, flags=re.M)
    if n != 3:
        raise ValueError("Expected exactly three timing fields")
    print(directory, hashlib.sha256(kept).hexdigest())
    return kept

first, second, saved = map(stable, ("reports", "repeat", "examples/community"))
if first != second:
    raise ValueError("Local replay differs")
# A checkout may use different line endings from the local .NET writer.
for content in (first, saved):
    lf = content.replace(b"\r\n", b"\n")
    if hashlib.sha256(lf).hexdigest() != "e4ed4335f9da14286ee9072dfee944f871a25d80663c42a4ebdc33643ef35e04":
        raise ValueError("Unexpected report contents")
PY
```
