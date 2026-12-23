# VWAP and ADX Reversion Ladder

Binance Spot · LINKUSDT · hourly · 2025 UTC · [JSON V2](strategy.json)

A low that pierces a Keltner channel and then closes back above its lower edge might signal that sellers are running out of inventory. The test here buys only if that repair still leaves substantial room to the day's volume-weighted price. Two independently protected lots let us measure whether a partial recovery actually leads to a full one.

**The hypothesis lost money.** The [cash replay](backtest.json) ended at 97,148.17058052 USDT from 100,000 USDT. Only ten of 38 positions reached both targets. Both halves of the year lost money, even though directional strength was low at entry.

## One attempt per UTC day

The graph uses completed bars only. C, H and L denote the current close, high and low. A bar stamped midnight belongs to the session that just ended. `level.session` and `level.vwapBands` use that convention, so the first hourly close of a new session is 01:00.

1. Compute typical price P = (H + L + C) / 3 and running session VWAP V = Σ(P × base volume) / Σ(base volume). For each bar retain P minus **that bar's** running V. The lower VWAP band is V minus the root mean square of the last eight such residuals, using the available session prefix if shorter. The band multiplier `bandRms` is 1.
2. Compute K = EMA(20) of P − 1.25 × Wilder ATR(14). Require **L < K < C** and C strictly below the lower VWAP band. ADX(14) must be strictly below `adxCeiling` = 24. Keltner and ADX histories continue across midnight.
3. Require V ≥ 1.012 × C (`discountRatio`) and H < (V + C) / 2. Even the nearer exit must be above the entire signal candle. This limits the price concession on entry relative to the space available for a rebound.
4. Only a flat account with a close from 06:00 through 19:00 inclusive can qualify. `cond.once` consumes the first qualifying event and resets on `day:sessionStart`. The candle checks alone produced 56 qualifying hours in that window, spread over 38 days.

## A ladder on the way out

A single event drives two market-entry `act.bracket` nodes. Both submit at the same timestamp. Each owns its own stop-market and limit pair. The engine nets the purchases into one long LINK position.

| Leg | Estimated notional ceiling at C | Profit limit | Hard stop |
| --- | --- | --- | --- |
| Near | Smaller of 4,000 USDT and 4% of free cash | (C + V) / 2 | 0.982 × C |
| Far | Smaller of 6,000 USDT and 6% of free cash | V | 0.982 × C |

The second bracket has `onlyWhenFlat: false` because the first fill can already be in the account. Both share the **same** flat check before either purchase. The second calculation can therefore see less free cash. The size parameters are `nearNotional` and `farNotional`. The stop multiplier `stopFactor` sets both stops. These are signal-based levels, frozen after tick rounding. A fill at one target cancels only that lot's stop.

At 23:00 UTC the cutoff cancels outstanding exits, then `act.close` sells the net remainder. The time window wraps through 05:59 to cover a missed cutoff. The sample ended every day flat. All parameters used their document defaults.

**Example from January 18.** At 18:00, K was 23.5108 between a low of 23.48 and close of 23.59. V was 24.2748 and ADX was 21.31. Both orders executed at 23.710. The near 169.56 LINK sold at 23.932 at 20:00, canceling its 23.165 stop. The far 244.10 LINK remained protected until the 23:00 cutoff canceled its orders and sold at 23.700. The net position earned 15.55036148 USDT.

## What the report says

| [Engine result](result.json) | 2025 |
| --- | ---: |
| Realized and total P&L | −2,851.82941948 USDT |
| Return | −2.851829% |
| Maximum hourly equity drawdown | 3,070.08022042 USDT (3.067404%) |
| Orders / fills / canceled orders | 242 / 145 / 97 |
| Closed positions / winners / losers | 38 / 16 / 22 |
| Open positions / rejected or denied orders / strategy faults | 0 / 0 / 0 |
| Commissions included | 732.58509948 USDT |

To reconstruct the following groups, take the six orders created at each entry, split the two brackets by quantity and inspect the two sell orders per lot. A filled limit means target, a filled stop means stop, and two cancellations mean the cutoff sold that lot. Sum the corresponding `positions.realizedPnl` values. The final `exitReason` alone hides partial recoveries.

| Near / far outcome | Positions | Net P&L (USDT) |
| --- | ---: | ---: |
| Target / target | 10 | +663.19229385 |
| Target / cutoff | 7 | +180.82589790 |
| Target / stop | 1 | −128.87118408 |
| Cutoff / cutoff | 7 | −674.52111950 |
| Stop / stop | 13 | −2,892.45530765 |

Across 76 purchases, 28 profit fills, 27 stop fills and 14 time exits, sales minus purchases were **−2,119.24432000 USDT before fees**. Maker fees were 129.26640043 on 28 fills. Taker fees were 603.31869905 on 117. Both rates were 0.1%. Market-order `filledQuantity × slippage` sums to 1,069.48760 USDT on buys and 314.48080 on cutoff sales. Those concessions already affect the gross figure. Even adding back both at fixed quantities leaves a gross loss of 735.27592 USDT.

## What can go wrong

- ADX lags. A first directional shock can arrive while ADX still describes a quiet market. A declining VWAP can make the frozen far target stale. The mean loss (168.22 USDT) exceeded three times the mean win (53.07).
- The 1.8% stop distance starts at the signal close. A worse purchase increases risk and a gap can skip the stop. The two submissions are sequential. Rejections, partial fills or a failed cancellation can leave a different split. The once-per-session guard prevents a second attempt.
- The replay uses cash netting, the default 10% bar-volume share per order, an open → nearer extreme → farther extreme → close path, limit-touch probability 1, zero latency, zero random slippage and seed 2025. Engine 1.0.1 still prices market buys halfway from close to high and market sells halfway to low, rounded to tick. Switching `barExecution` to `highFirst` or `lowFirst` preserved the ending balance. None of these bar models observes the queue. This is one in-sample year.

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
    "LINKUSDT": "f12af550d1a547f5ccfea80f26be65b28a4d20a9c1e9905e4af383d9e5b02a95",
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

These fixed simulation rules use a 0.001 USDT price tick, 0.01 LINK quantity step and 5 USDT minimum. Metadata timestamps are pinned to the start of the sample. No live exchange filters are queried.

```bash
cat > LINKUSDT.json <<'JSON'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/LINKUSDT",
  "rawSymbol": "LINKUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "baseCurrency": "LINK",
  "quoteCurrency": "USDT",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 3,
  "sizePrecision": 2,
  "priceIncrement": "0.001",
  "sizeIncrement": "0.01",
  "multiplier": "1",
  "lotSize": "0.01",
  "minQuantity": "0.01",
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

example=examples/community/slx202-v2-vwap-adx-reversion-ladder
dotnet restore src/Bytex.Cli
bytex() { dotnet run --project src/Bytex.Cli --no-restore -- "$@"; }

bytex catalog add-instrument --path ./catalog --file LINKUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file LINKUSDT-2025-1h.csv \
  --instrument bx-market:v2/BINANCE/LINKUSDT --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/LINKUSDT/hour/1/last/provider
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

run = "slx202-v2-vwap-adx-reversion-ladder"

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
    if hashlib.sha256(lf).hexdigest() != "7f6dde7f0a5a51d9a4c80afa2937525c471240a65530991ee14fa1fdea1a14f5":
        raise ValueError("Unexpected report contents")
PY
```
