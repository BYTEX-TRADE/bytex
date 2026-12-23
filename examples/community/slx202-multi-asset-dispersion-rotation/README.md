# Multi-Asset Dispersion Rotation

Binance Spot · BTCUSDT, ETHUSDT, SOLUSDT · hourly · 2025 UTC · [C# plugin](Slx202DispersionRotation.csproj)

If all three coins rally together, there may be little information in a ranking. This strategy waits for their returns to separate, then invests only in names with positive momentum that beat the cross-sectional average. Relative performance determines **which coins and in what proportions**. The estimated volatility of the candidate basket determines **how much capital** to commit.

The [replay](result.json) lost **5,109.93770319 USDT** from a dedicated 100,000 USDT cash account. A deadband removed 78 fills versus the same model without it. That saved 67.68896835 USDT of commissions, too little to rescue the strategy.

## From three clocks to one allocation

[DispersionRotationStrategy](DispersionRotationStrategy.cs) subscribes to three one-hour last-price series. It takes the first valid, non-revision close for each instrument at an hourly UTC boundary. Only a complete timestamp advances the three rolling windows. Duplicate and late updates do not advance them. A missing hour or incomplete panel clears the histories and requests liquidation on the next complete panel. Reversing the three `data` entries in the [configuration](backtest.json) produced the same result bytes apart from timing.

The [model](DispersionModel.cs) needs 169 contiguous hourly observations. It decides at 00:00 UTC. All thresholds below are fractions in the payload.

1. **Measure separation.** For coin i, compute mᵢ = price[t − 6] / price[t − 168] − 1. This omits the last six hours from the seven-day lookback. Compute the mean m̄ and population standard deviation D across the three returns.
2. **Switch the gate.** When inactive, switch on when D ≥ 2%. Once active, require D > 1.25% to stay active. A small change near the entry threshold does not force another round trip. The gate can stay active while every score is zero.
3. **Pick the basket.** Score each name as max(0, mᵢ − max(0, m̄)). Normalize by the sum to obtain proportions bᵢ. An inactive gate or zero sum gives cash. One or two coins can qualify. No benchmark coin is privileged.
4. **Estimate joint risk.** Apply today's b to each of the last 96 hourly vectors of simple returns. Compute their portfolio return series `Σ bᵢ rᵢ` and multiply its population standard deviation by √8,760. This incorporates cross-covariances. It estimates the risk of holding the proposed mix today. Historical orders never use future weights.
5. **Scale once.** For annualized volatility σ > 0, gross fraction G = min(0.15 / σ, 0.45, 0.30 / max(b)). Target weights are G × b. Zero volatility gives cash. The volatility target limited 145 daily allocations and the single-name cap limited another 27. The gross cap never bound first.

**First trade.** At January 16 00:00 UTC, momentum was +3.7713% for BTC, −0.0445% for ETH and +0.1165% for SOL. D was 1.7621%, below the activation threshold but above the stay-active threshold. Only BTC cleared the hurdle. Forecast basket volatility was 47.32% annualized. The 30% name limit bound first. The strategy bought 0.29851 BTC against a 100,497.35 USDT reference at 100,503.70 USDT.

## Execution, cash and turnover

A dedicated cash account holds the shared USDT balance. Portfolio value is quote cash plus strategy-owned units at the synchronized closes. The strategy separately accumulates sales, purchases and commissions from `OnOrderFilled` and checks its cash reconstruction against the account to within 0.01 USDT before rebalancing.

- A nonzero target within **2.5 percentage points** of current portfolio weight keeps its existing units, even if those units are zero. Zero targets always request an exit. If retaining positions would breach a target cap, the model uses all unadjusted targets.
- Round target units down to lots. Send reduce-only sales before purchases as immediate-or-cancel market orders. The buy budget starts at **pre-sale** free USDT. Each buy reserves its quantity times the signal bar's high including the taker fee. Orders below the configured size or notional minimum are skipped. Open or in-flight orders block another rebalance.
- Failed full cash exits are retried on fresh complete panels. Routine residual drifts wait for the next decision. `flattenFrom` is December 31 00:00 UTC and prevents any new risk from that point. The last actual sale occurred December 13. No end-of-data sale was needed.

## Results and diagnostics

| Measure | Engine 1.0.1 |
| --- | ---: |
| Input bars / synchronized equity samples | 26,280 / 8,760 |
| Ending cash, all three inventories zero | 94,890.06229681 USDT |
| Total and realized P&L | −5,109.93770319 USDT (−5.109938%) |
| Maximum hourly equity drawdown | 16,477.52033924 USDT (15.857970%) |
| Net positions closed / winners / losers | 69 / 23 / 46 |
| Orders / fills / buys / sells | 220 / 220 / 101 / 119 |
| Open positions / rejections / strategy faults | 0 / 0 / 0 |

Each row below sums fills by `marketKey`. Turnover counts purchases and sales. Net cash contribution is sales less purchases less commissions. Flat terminal balances make the contributions additive.

| Coin | Fills | Turnover (USDT) | Fees (USDT) | Net contribution (USDT) |
| --- | ---: | ---: | ---: | ---: |
| BTC | 59 | 947,826.50244890 | 947.82650245 | −2,538.90759455 |
| ETH | 85 | 1,028,078.33635500 | 1,028.07833637 | +210.78672463 |
| SOL | 76 | 830,345.28327000 | 830.34528327 | −2,781.81683327 |
| Total | 220 | 2,806,250.12207390 | 2,806.25012209 | −5,109.93770319 |

The realized pre-fee loss was 2,303.68758110 USDT. All fills took liquidity at 10 bp. Market slippage measured by `filledQuantity × slippage` was 1,971.00283710 USDT on buys and 3,424.68195750 on sales, **already reflected in execution prices**. The simulator charges half the close-to-high distance on buys and half the close-to-low distance on sales, rounded to tick. It uses the standard open, nearer extreme, farther extreme, close path, a 10% per-order bar-volume share, zero random slippage, zero latency and seed 2025.

**Deadband control.** With only `weightBand` changed to 0, fills rose to 298, turnover to 2,873,939.09038440 USDT and commissions to 2,873.93909044 USDT. Ending cash fell to 94,677.90523716 USDT. The deadband improved net results by 212.15705965 USDT. The change includes different holdings and fill prices as well as the fee reduction.

**Realized risk.** At the 8,760 closes after trading, the account was flat for 4,632 hours, held one coin for 3,096 and two for 1,032. Mean gross exposure was 10.79%. The population standard deviation of the 8,759 consecutive USDT equity returns times √8,760 was 10.46%. A 15% target for an active basket can coexist with much lower full-year risk.

## What can go wrong

- With three names, one collapsing coin can create high dispersion. The least weak name can still fall. Returns skip the latest six hours, so a sudden reversal can leave a stale winner.
- A 96-hour covariance estimate can miss a common shock. Prices and cash move between decisions. The largest marked single-name weight reached 31.30% against a 30% sizing limit. The model does not continuously enforce that limit.
- A missing feed delays liquidation until prices synchronize. Partial fills, subminimum dust, fees charged in base units and shared accounts can break the cash assumptions. This plugin targets a continuous replay from cash. It does not checkpoint live inventory or recover an interrupted session.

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
    "BTCUSDT": "419c653aacc1d53b2a3ff9f9f406994ee348e14a8de4c0c506710fa7d3c1ffd9",
    "ETHUSDT": "7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d",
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

These fixed simulated USDT pairs all use a 0.01 price tick, 5 USDT minimum and 10 bp on either side. Lot steps are 0.00001 BTC, 0.0001 ETH and 0.001 SOL. Both Bytex project references are supplied by the host. The Release output directory contains just the strategy DLL and its metadata.

```bash
cat > BTCUSDT.json <<'JSON'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "baseCurrency": "BTC",
  "quoteCurrency": "USDT",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 5,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.00001",
  "multiplier": "1",
  "lotSize": "0.00001",
  "minQuantity": "0.00001",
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
cat > ETHUSDT.json <<'JSON'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/ETHUSDT",
  "rawSymbol": "ETHUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "baseCurrency": "ETH",
  "quoteCurrency": "USDT",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 4,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.0001",
  "multiplier": "1",
  "lotSize": "0.0001",
  "minQuantity": "0.0001",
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

example=examples/community/slx202-multi-asset-dispersion-rotation
dotnet restore src/Bytex.Cli
bytex() { dotnet run --project src/Bytex.Cli --no-restore -- "$@"; }

bytex catalog add-instrument --path ./catalog --file BTCUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file BTCUSDT-2025-1h.csv \
  --instrument bx-market:v2/BINANCE/BTCUSDT --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider
bytex catalog add-instrument --path ./catalog --file ETHUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file ETHUSDT-2025-1h.csv \
  --instrument bx-market:v2/BINANCE/ETHUSDT --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider
bytex catalog add-instrument --path ./catalog --file SOLUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file SOLUSDT-2025-1h.csv \
  --instrument bx-market:v2/BINANCE/SOLUSDT --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/1/last/provider
dotnet build "$example/Slx202DispersionRotation.csproj" -c Release --nologo --verbosity minimal -warnaserror
plugins="$example/bin/Release/net10.0"
bytex --plugins "$plugins" backtest --config "$example/backtest.json" --output ./reports
bytex --plugins "$plugins" backtest --config "$example/backtest.json" --output ./repeat
```

### Optional deadband control

Run after the main replay. This creates a separate configuration and report. The checked-in result always uses the 2.5 percentage point band.

```bash
python3 - <<'PY'
import json
from pathlib import Path

cfg = json.loads(Path("examples/community/slx202-multi-asset-dispersion-rotation/backtest.json").read_bytes())
cfg["strategies"][0]["payload"]["weightBand"] = 0
Path("no-band.json").write_text(json.dumps(cfg), encoding="utf-8")
PY
bytex --plugins "$plugins" backtest --config ./no-band.json --output ./no-band
```

### Compare the evidence

Compare raw bytes after deleting only the three top-level wall-clock lines. The two local results must match exactly. The additional pinned digest uses LF for portability between checkouts. No JSON is re-serialized or sorted.

```bash
python3 - <<'PY'
import hashlib
import re
from pathlib import Path

run = "slx202-multi-asset-dispersion-rotation"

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
    if hashlib.sha256(lf).hexdigest() != "a89edcd0c3ef786df7b07d517e9a36c4846ba0bb798338b19ca4e3a0ae7246d5":
        raise ValueError("Unexpected report contents")
PY
```
