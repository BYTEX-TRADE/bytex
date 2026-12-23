# Regime-Gated Volatility Range Grid

Binance Spot · AVAXUSDT · 1 hour · 2025 · [Apache-2.0](../../../LICENSE)

A permanent buy grid keeps adding inventory through a sell-off. A rally can also leave it quoting a range the market has already left. This strategy waits for weak directional pressure and enough room above a slow moving average for **the whole grid**. It stops quoting on the first failed test and sells any remaining AVAX.

The [2025 replay](result.json) finished flat after 74 grid cycles. It **lost 838.72 USDT** after commissions. The grid completed many profitable pairs, but the price moves captured across all fills were too small to cover trading costs.

## How it trades

[The document](strategy.json) evaluates once per hourly close. The 200-hour EMA is the longest warm-up. The gate stays closed until all three inputs are ready.

1. `hour` feeds `ind.adx`, `ind.ema` and `level.channel`. The channel fits a straight line to the latest 24 closes, including this one. Its endpoints for this hour are the fitted value at the newest close plus and minus two root-mean-square residuals.
2. `regime` combines three tests with `cond.all`. ADX(14) must be below 24, the lower channel edge must be above EMA(200), and `cond.inBand` must put the close strictly between the two edges. Together these require **EMA < lower < close < upper**. A close just above the EMA cannot arm a ladder that extends below it.
3. `confirmed` needs three consecutive qualifying closes. It drives `grid:enable`. On arming, `act.grid` samples `channel:lower` and `channel:upper` at `from` and `to`. It places five equally spaced buy limits including both endpoints, rounding each price to the tick. The gate follows the current channel every hour. Resting levels retain their original prices until disarm.
4. An entry fill gives its rung a sell limit at the rounded rung price times 1.006, rounded again to the tick. The target uses the rung even when the execution improves on that price. A completed sell observed while enabled restores a buy at the original rung.
5. One failed test immediately resets the count. The grid cancels resting buys **and** sells. Wiring `grid:armed → cond.not → act.close` makes the close run after cancellation. On that rising trigger it submits a reduce-only market order if any net inventory remains. The next arm requires three fresh qualifying closes.

**One rung in the report.** At 22:00 UTC on January 16 the grid placed a buy at 39.862 USDT per AVAX. It filled at 23:00. The paired sell filled at 40.101 at 00:00 on January 17, and the grid replaced the 39.862 buy. At 08:00 ADX was about 25.57 and all five pending buys were canceled. The order IDs end in `-3`, `-8` and `-9` for that entry, sale and refill.

### Document parameters

| `$param` | Default | Role |
| --- | ---: | --- |
| `adxPeriod` | 14 h | Wilder directional strength window |
| `adxCap` | 24 | Exclusive ADX ceiling, in index points |
| `macroPeriod` | 200 h | EMA of hourly closes under the channel |
| `lookback` | 24 h | Regression window |
| `bandWidth` | 2 | Residual standard deviations on either side |
| `confirmBars` | 3 | Consecutive closes to arm |
| `levels` | 5 | Number of buy levels, including both bounds |
| `profitPerGrid` | 0.6% | Gross sell offset above each rung |
| `sizePerLevel` | 50 AVAX | Fixed base quantity per rung |

## Results and execution costs

The [cash configuration](backtest.json) starts with 100,000 USDT and zero AVAX, uses netting and has no parameter overrides. All 8,760 bars ran. The USDT row in `currencies` and the `trades` object give the following figures.

| Measure | 2025 result |
| --- | ---: |
| Ending balances | 99,161.27800000 USDT and 0 AVAX |
| Realized and total P&L | −838.72200012 USDT |
| Unrealized P&L | 0 USDT |
| Return | −0.838722% |
| Commissions already included in P&L | 1,148.52200000 USDT |
| Maximum drawdown on hourly equity | 993.82565011 USDT (0.992627%) |
| Closed net positions | 101 (66 winners, 35 losers, 65.35% win rate) |
| Open positions / faulted strategies | 0 / 0 |
| Orders / fills / cancellations | 1,120 / 833 / 287 |
| Rejected or denied orders | 0 |

The 833 fills comprise 490 limit buys, **286 paired limit sales** and 57 market exits. The sales led to 244 same-price refills. The other 42 filled on disarm bars, when the node skips refilling. The 74 distinct cancellation times mark 74 shutdowns over 633 enabled hours. At 57 of them the strategy still needed a market exit. Every cycle ended flat. The net position count combines overlapping rungs.

At five times 50 AVAX, peak inventory was 250 AVAX. The largest initial ladder cost 9,965.55 USDT at its limit prices before fees. Cash never ran short. Both maker and taker rates were 0.1% per fill. About 309.80 USDT of gross gains across the year fell short of 1,148.52 USDT in commissions. The engine's position P&L and cash change differ by 0.00000012 USDT from rounding.

### What can go wrong

- With `postOnly: false`, buys at or above the market can execute immediately. Of 490 buys, 220 took liquidity. All grid limits are good till canceled. The simulation uses `ohlcPath` (open, nearer extreme, other extreme, close), fill probability 1 on a limit touch, zero slippage probability, zero latency and seed 2025. Hourly bars cannot establish actual queue priority, spread, latency or intrabar liquidity.
- A gap can fill several buys before a failed close is visible. A moving EMA can overtake a frozen rung. A defensive sale can realize a loss, and an early trend exit can cut off a recovery. A strategy stop cancels resting orders without guaranteeing liquidation. The last regime here ended before the data did.
- The market choice is in-sample. With the same channel and gate, ETHUSDT ended with an open position. AVAXUSDT gave a complete set of arm and disarm cycles. One selected year cannot establish an edge or a future drawdown limit.

## Reproduce the run

Use Bytex [`a0e400c3438e29dd0839bca6b081491c097606b2`](https://github.com/BYTEX-TRADE/bytex/commit/a0e400c3438e29dd0839bca6b081491c097606b2) with this example present. Run the blocks in order in Bash from the repository root with .NET 10, Python 3 and a fresh `./catalog`. The input is [Binance Spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints) from the [public market data endpoint](https://developers.binance.com/docs/binance-spot-api-docs/faqs/market_data_only).

The manifest identifies `binance-spot-AVAXUSDT-1h-2025.csv` by these two SHA-256 digests. Both CSVs have an ASCII header, CRLF line endings and a final newline.

| Timestamp convention | SHA-256 |
| --- | --- |
| Hour open | `858b4904143ca34d38c6522a273f981f4cb220510f2df550641a4acfc0e9f223` |
| Following hour boundary | `80a7962f57f5bc1b9d5cca50f6a40757fe52b4f6123a32c825f3a9df96d04c3c` |

### Fetch and close-stamp

The requested opens run from 2025-01-01 00:00 through 2025-12-31 23:00 UTC. Add exactly 3,600,000 ms to the **open** timestamp and keep the exchange's price and volume strings. The resulting event times run from 2025-01-01 01:00 through 2026-01-01 00:00 UTC inclusive. This includes the final hour of December. The config uses Unix nanoseconds for these bounds.

The block can also start from the original open-stamped CSV in the working directory. It checks the hash before shifting any timestamps.

```bash
python3 - <<'PY'
import csv
import hashlib
import json
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import urlopen

start, end, hour = 1735689600000, 1767225600000, 3600000
source = Path("binance-spot-AVAXUSDT-1h-2025.csv")
header = ["timestamp", "open", "high", "low", "close", "volume"]

def write_csv(path, rows):
    with path.open("w", encoding="ascii", newline="") as f:
        out = csv.writer(f, lineterminator="\r\n")
        out.writerow(header)
        out.writerows(rows)

def check(path, expected):
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    print(path, digest)
    if digest != expected:
        raise SystemExit("CSV checksum mismatch")

if not source.exists():
    rows = []
    cursor = start
    while cursor < end:
        query = urlencode(dict(symbol="AVAXUSDT", interval="1h", startTime=cursor,
                               endTime=end - 1, limit=1000))
        with urlopen("https://data-api.binance.vision/api/v3/klines?" + query,
                     timeout=45) as response:
            page = json.load(response)
        if not page or page[0][0] != cursor:
            raise SystemExit("Missing hour at " + str(cursor))
        rows.extend(row[:6] for row in page)
        cursor = page[-1][0] + hour
    if [row[0] for row in rows] != list(range(start, end, hour)):
        raise SystemExit("Expected 8,760 contiguous hourly opens")
    write_csv(source, rows)

check(source, "858b4904143ca34d38c6522a273f981f4cb220510f2df550641a4acfc0e9f223")
closed = Path("avax-close.csv")
with source.open(encoding="ascii", newline="") as f:
    rows = csv.reader(f)
    next(rows)
    write_csv(closed, ([int(t) + hour, *values] for t, *values in rows))
check(closed, "80a7962f57f5bc1b9d5cca50f6a40757fe52b4f6123a32c825f3a9df96d04c3c")
PY
```

### Build the catalog and run

The following instrument definition pins the supplied catalog's spot rules, including a 0.001 USDT price tick, a 0.01 AVAX size step and a 5 USDT minimum notional. Its two metadata timestamps describe the instrument snapshot. Only the CSV supplies candles. Using the snapshot avoids changes in live exchange filters.

```bash
cat > AVAXUSDT.json <<'JSON'
{
  "kind": "CurrencyPair", "id": "bx-market:v2/BINANCE/AVAXUSDT",
  "rawSymbol": "AVAXUSDT", "assetClass": "crypto", "instrumentClass": "spot",
  "quoteCurrency": "USDT", "baseCurrency": "AVAX", "settlementCurrency": "USDT",
  "isInverse": false, "pricePrecision": 3, "sizePrecision": 2,
  "priceIncrement": "0.001", "sizeIncrement": "0.01", "multiplier": "1",
  "lotSize": "0.01", "maxQuantity": "90000.00", "minQuantity": "0.01",
  "maxNotional": "9000000.00000000 USDT", "minNotional": "5.00000000 USDT",
  "maxPrice": "10000.000", "minPrice": "0.001",
  "marginInit": 0, "marginMaint": 0, "marginSource": "notMargined",
  "makerFee": 0.001, "takerFee": 0.001,
  "eventTime": 1797235500414745600, "createdTime": 1797235500414745600
}
JSON

bytex() {
  dotnet run --project src/Bytex.Cli -- "$@"
}

example=examples/community/slx202-regime-adaptive-grid
bytex catalog add-instrument --path ./catalog --file AVAXUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file avax-close.csv \
  --instrument bx-market:v2/BINANCE/AVAXUSDT --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider
bytex documents validate --document "$example/strategy.json"
bytex documents validate --document "$example/strategy.json" --catalog ./catalog
bytex backtest --config "$example/backtest.json" --output ./reports
bytex backtest --config "$example/backtest.json" --output ./repeat
```

Both validations should exit 0 with zero warnings. Without a catalog, the additional `INFO CONTEXT_SKIPPED` line is expected. Compare the two reports with the submitted [raw engine output](result.json) without parsing or reordering any events.

```bash
python3 - <<'PY'
import hashlib
import re
from pathlib import Path

name = "slx202-regime-adaptive-grid"
def stable(root):
    raw = (Path(root) / name / "result.json").read_bytes()
    data, count = re.subn(rb'^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]*\r?\n',
                          b"", raw, flags=re.M)
    if count != 3:
        raise SystemExit("Missing timing fields")
    print(root, hashlib.sha256(data).hexdigest())
    return data

a, b, shipped = map(stable, ["reports", "repeat", "examples/community"])
if a != b or a != shipped:
    raise SystemExit("Result bytes differ")
PY
```

The two local runs must match byte for byte after removing only those timing lines. The verified Windows output (CRLF) hashes to `0c37ad89f5bf8bb61eb93a91af6ca069ad9920133d5a3340ae0751dfeef3d7c4`. If Git or the runtime uses LF instead, the same content hashes to `5a34046bf14a50e5a1b7b3952132e5a95385c8c71c41dc781e4ea85cb7e15494`. Use matching line endings when comparing the checkout with a local report.

**Repository test note.** At the pinned revision, `ShippedExampleTests` treats a saved `result.json` as a strategy document and rejects `runId`. [Issue #4](https://github.com/BYTEX-TRADE/bytex/issues/4) tracks this and [PR #5](https://github.com/BYTEX-TRADE/bytex/pull/5) proposes the result reader. The report stays in its original engine format.
