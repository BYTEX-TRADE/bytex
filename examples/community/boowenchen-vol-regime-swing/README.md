# BTC volatility regime swing

This long-only strategy looks for a quiet market that breaks upward as
volatility recovers. The idea is that a breakout with a moderate increase
in trading range may persist, while a large shock may already have spent
the move. The 2025 sample lost money. Eight of eleven trades lost, and
the largest winner earned most of the profits from the three winners.

## Decision rules

Evaluate each completed four-hour Binance BTCUSDT spot candle in UTC.
The volatility ratio is Wilder ATR(6) divided by ATR(42). Those periods
correspond to one day and one week of four-hour bars. The indicators
continue updating in every phase.

1. **Scan.** Arm after two consecutive closes with a ratio at or below
   0.85, once the 120-bar EMA is ready and the six-bar cooldown after
   any position close has elapsed.
2. **Armed.** On any of the next 12 closes, buy at market if the ratio
   is at least 0.95 and below 1.50 and the close exceeds both the EMA
   and the highest high of the preceding 12 bars. The current high is
   excluded. A ratio of 1.50 or more cancels the setup. An unused setup
   expires after the twelfth opportunity.
3. **Manage.** Submission disables further entries. Rejection or a
   completed exit returns the strategy to scanning. The order and
   `risk.exit` nodes remain active across transitions.

The initial stop level is the signal close minus twice ATR(6). Both sizing
and protection use that level. Quantity in BTC is the smaller of 0.5% of
free USDT divided by the stop distance and 25% of free USDT divided by
the close, subject to instrument rounding. One position at a time, with
no leverage or averaging down. Fees, gaps and slippage can take losses
past the sizing budget.

One R is the distance between the fill and the initial stop. A resting
stop-market order and a 3R limit target protect the position. On closes
at least 1R in profit, raise the stop to two current ATR(6) below the
close if that tightens it. Close at market after 42 bars if still open.
The replay uses the document's parameter defaults with no overrides.

## 2025 replay

BYTEX commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK
`10.0.405`. The input comprises 2,190 contiguous four-hour bars from
2025-01-01 through 2025-12-31, including warm-up. The first close is
03:59:59.999 UTC on January 1 and the last is 23:59:59.999 UTC on
December 31. Timestamps use Binance's close time in milliseconds.

| Measure in [result.json](result.json) | Value |
|---|---:|
| Orders / fills | 33 / 22 |
| Closed / open positions | 11 / 0 |
| Winners / losers | 3 / 8 |
| Starting balance (USDT) | 100000 |
| Ending balance (USDT) | 97079.78555190 |
| Net P&L (USDT) | -2920.21444810 |
| Return (%) | -2.920214448100 |
| Commissions (USDT) | 443.66834920 |
| Maximum drawdown (USDT) | 2980.61687383 |
| Maximum drawdown (%) | 2.9788175957440984992631245500 |
| Profit factor | 0.3105449422345326606231476335 |
| Sharpe ratio | -1.2981889713734642 |

Ten exits filled on stops, including trailing stops, and one hit the
target. The account ended flat. Before fees the loss was 2476.54609890
USDT. This is one small historical sample with no out-of-sample test.

The cash simulator charges 10 basis points per fill on either side.
It visits the open, the nearer extreme, the other extreme and the close.
Each order can use up to 10% of bar volume. No fill hit that bound.
The fill model uses seed 42, fills limits on touch and adds one tick
of adverse slippage to market entries. All 11 entries filled at the
signal close plus 0.01 USDT. Zero latency and bar-level execution skip
order-book queues and market impact. Live fills could differ materially.

## Reproduce

Run these blocks in order in one Bash session from the repository root
with Python 3, .NET 10 and `sha256sum`. Start with a fresh work directory
to avoid appending duplicate bars. The [Binance public market-data API](https://github.com/binance/binance-spot-api-docs/blob/master/faqs/market_data_only.md)
requires no credentials. The SHA-256 covers the normalized CSV including
its header and LF line endings.

```bash
set -e
s=examples/community/boowenchen-vol-regime-swing
work=./data/vol-regime-2025
mkdir -p ./data
mkdir "$work"
dotnet run --project src/Bytex.Cli -- documents validate --document "$s/strategy.json"
cli=src/Bytex.Cli/bin/Debug/net10.0/bytex.dll

python3 - "$work/btc.csv" <<'PYTHON'
import csv
import json
import sys
from urllib.request import urlopen

start, end, step = 1735689600000, 1767225600000, 14400000
url = "https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=4h"
with open(sys.argv[1], "w", newline="", encoding="ascii") as output:
    writer = csv.writer(output, lineterminator="\n")
    writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    while start < end:
        with urlopen(f"{url}&startTime={start}&endTime={end-1}&limit=1000", timeout=30) as response:
            rows = json.load(response)
        if not rows:
            raise ValueError(f"Missing data at {start}")
        for row in rows:
            if row[0] != start or row[6] != start + step - 1 or start >= end:
                raise ValueError(f"Unexpected bar at {start}")
            writer.writerow([row[6], *row[1:6]])
            start += step
PYTHON
echo "9f2ab26f885fd31a690f6e8a8264ad83de4169223cbfff88427ffbe36f552b91  $work/btc.csv" | sha256sum -c -
```

Use a fixed spot instrument definition so that future exchange rule
changes leave the replay unchanged. The tick, size step and minimum
notional are simulation inputs.

```bash
cat > "$work/instrument.json" <<'JSON'
{
  "kind": "CurrencyPair", "id": "bx-market:v2/BINANCE/BTCUSDT", "rawSymbol": "BTCUSDT",
  "assetClass": "crypto", "instrumentClass": "spot",
  "baseCurrency": "BTC", "quoteCurrency": "USDT",
  "pricePrecision": 2, "priceIncrement": "0.01",
  "sizePrecision": 5, "sizeIncrement": "0.00001",
  "minQuantity": "0.00001", "minNotional": "5 USDT",
  "makerFee": 0.001, "takerFee": 0.001
}
JSON
dotnet "$cli" catalog add-instrument --path "$work/catalog" --file "$work/instrument.json"
dotnet "$cli" catalog import-csv --path "$work/catalog" --file "$work/btc.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet "$cli" catalog check --path "$work/catalog"
dotnet "$cli" documents validate --document "$s/strategy.json" --catalog "$work/catalog"
dotnet "$cli" backtest --config "$s/backtest.json" --output "$work/reports"
```

The engine records wall-clock timing for each run. Compare every other
field, including the ordered fills and equity curve, at decimal precision.

```bash
python3 - "$s/result.json" "$work/reports/vol-regime-2025/result.json" <<'PYTHON'
import json
import sys
from decimal import Decimal

def replay(path):
    with open(path, encoding="utf-8") as report:
        data = json.load(report, parse_float=Decimal)
    for field in ("runStarted", "runFinished", "elapsedSeconds"):
        del data[field]
    return data

if replay(sys.argv[1]) != replay(sys.argv[2]):
    raise SystemExit("Replay differs")
print("Replay matches")
PYTHON
```

### Sensitivity checks

Forcing either extreme first produced the same fills and equity curve.
Doubling both commission rates reduced the ending balance to
96641.12330560 USDT. These checks vary one assumption at a time and
write separate reports.

```bash
for mode in highFirst lowFirst doubleFees; do
  case "$mode" in
    doubleFees) sed 's/0\.001/0.002/g' "$s/backtest.json" ;;
    *) sed "s/ohlcPath/$mode/" "$s/backtest.json" ;;
  esac > "$work/$mode.json"
  dotnet "$cli" --log-level Warning backtest --config "$work/$mode.json" --output "$work/$mode"
done
```
