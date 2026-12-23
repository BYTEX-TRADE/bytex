# Adaptive Liquidity TWAP Execution

Binance Spot · ETHUSDT · hourly · 2025 UTC · [C# plugin](Slx202AdaptiveLiquidityTwap.csproj)

What does waiting one hour for a passive fill cost? This experiment holds the trading mandate fixed and changes how each slice reaches the venue. It measures price moves **while waiting** separately from the simulator's market-order slippage.

The [submitted run](result.json) lost **4,337.80109500 USDT**. It beat crossing every slice immediately by 4,311.16356500 USDT. A simpler policy that offered every slice passively first did even better, by 894.88075500 USDT. On these data, the volatility and volume filters gave up more price improvement than they saved in delay.

## Fixed demand, adaptive execution

The weekly cycle is a repeatable execution benchmark. It makes no forecast about the return from Monday to Wednesday. The [strategy](AdaptiveLiquidityTwapStrategy.cs) uses ordinary `SubmitOrder` and `CancelOrder` commands through the Engine order policy and `OrderCoordinator`. One local parent tracks the mandate. Only its actual children appear in the order report.

1. At 06:00 UTC on Monday, if flat and warmed up, plan to buy 6 ETH. At 06:00 Wednesday plan to sell the actual long inventory, reduce-only. Work six equal slots at 06:00, 08:00, 10:00, 12:00, 14:00 and 16:00. At slot j, round the cumulative target j/6 of the parent down to lots and subtract actual parent fills. This carries forward a missed quantity without duplicating earlier fills.
2. Update Wilder ATR(12) and ATR(96) on the completed bar. Let R be this hour's base volume divided by the mean of the **preceding** 24 hours. Send an immediate-or-cancel market child if fast ATR ≥ 1.35 × slow ATR or R < 0.60. There were 37 volatility triggers and 127 additional low-volume triggers. Thirteen of the 37 also had low volume.
3. Otherwise place a post-only GTC limit below the close to buy or above it to sell. The distance is max(one tick, 0.20 × fast ATR × clamp(R, 0.5, 1.5)), then round the quote to the tick. A busier completed hour permits more price improvement. The next bar is the first chance to fill.
4. At the next close, request cancellation of any resting remainder. Only a confirmed cancellation in the original two-hour slot allows a market fallback. Subtract all earlier fills from that child's original quantity. A fully filled quote gets no replacement. An outstanding child blocks a second child. Denials, expirations and rejections retire the child. A late acknowledgment cannot start a stale fallback.
5. Buys reserve the bar high plus the taker fee against free cash. Sales cannot exceed either free ETH or this strategy's position. Enforce the lot and minimum notional. A gap retires the parent and resets the signal windows. Revisions and duplicate timestamps cannot initiate another slice. Stopping cancels a resting quote without crossing it.

In the [cash configuration](backtest.json) all 104 parents completed, with 312 ETH bought and 312 sold. Each slice filled once for 1 ETH. All 52 positions peaked at 6 ETH. In a separate partial-fill test a 0.4 ETH passive fill caused a fallback request for just 0.6 ETH. When that IOC could not fill, the next slot requested 1.6 ETH and the parent still completed at 6.

## Accounting for execution

Positive numbers below are costs in USDT. Use signed quantity q, positive for a purchase and negative for a sale. A is the 06:00 parent arrival close, S the scheduled slice close, P the execution price and F the actual market order's `OrderFilled.FillReferencePrice`. [ExecutionCosts](ExecutionCosts.cs) accumulates the components in fill callbacks and logs them at shutdown. All 279 aggressive fills had a reference.

| Component | Calculation | USDT |
| --- | --- | ---: |
| Schedule movement | Σ q(S − A) on all fills | −3,568.57 |
| Passive price improvement | Σ q(P − S) on 345 maker fills | −2,356.73 |
| Waiting for cancellation | Σ q(F − S) on 115 replacements | +1,844.64 |
| Market concession | Σ q(P − F) on 164 immediate crosses | +1,161.97 |
| Market concession | Σ q(P − F) on 115 replacements | +693.46 |
| Maker commission | 7.5 bp on 1,059,963.58 USDT | +794.97268500 |
| Taker commission | 10 bp on 851,058.41 USDT | +851.05841000 |

The report keeps S in each order's `sizingReferencePrice`, including replacements. The event's F can be recovered from the CSV close at the market fill timestamp. The saved order's `slippage` is per unit. Summing `filledQuantity × slippage` for market children gives **1,855.43 USDT**. Passive fills use their own limit prices as order slippage references, so use S for their economic improvement. Join trades to orders by `clientOrderId`.

**A missed sale.** On January 8 at 16:00 UTC, S was 3,346.73. The sell limit with order suffix `-12` was canceled. At 17:00 the market replacement `-13` had F = 3,314.03 and P = 3,312.87. Waiting cost 32.70 USDT, crossing cost 1.16, and commission cost 3.31287. Charging the full difference as market slippage would hide most of the risk.

### Reconciliation

The hypothetical difference between sales and purchases at the six scheduled closes was −1,348.43 USDT. Waiting and execution cost another 1,343.34 and the two fees together cost 1,646.031095. That gives the reported loss. At the **parent arrival closes** the same demand would have lost 4,917.00 before fees. Favorable scheduling explains why actual trading beat that benchmark while losing money. All price effects are already in the fills.

| [Engine result](result.json) | Value |
| --- | ---: |
| Starting / ending cash | 100,000 / 95,662.19890500 USDT |
| Realized and total P&L | −4,337.80109500 USDT (−4.337801%) |
| Maximum hourly equity drawdown | 9,141.53387500 USDT (8.870358%) |
| Orders / fills / canceled limits | 739 / 624 / 115 |
| Completed positions / winners / losers | 52 / 23 / 29 |
| Open positions / rejections / strategy faults | 0 / 0 / 0 |

### Controls on the same schedule

| Replay | Maker / taker fills | Commissions (USDT) | Net P&L (USDT) |
| --- | ---: | ---: | ---: |
| Submitted | 345 / 279 | 1,646.03109500 | −4,337.80109500 |
| Immediate market only | 0 / 624 | 1,911.74466000 | −8,648.96466000 |
| Both fee rates at 10 bp | 345 / 279 | 1,911.02199000 | −4,602.79199000 |
| Passive first on every sample slot | 477 / 147 | 1,547.08034000 | −3,442.92034000 |

The passive-first control raises the volatility threshold to 5 and lowers the volume threshold to 0.01. Every slot qualified in this sample. All four runs traded identical parent amounts. Gross improvement over immediate markets was 4,045.45 USDT, plus 265.713565 of lower commissions. The largest weakness is the simulated cost of crossing. The model pushes a buy halfway from close to high and a sale halfway to low, rounded to tick. The immediate-only control incurred 5,388.79 USDT of this cost.

## What can go wrong

- Hourly volume is a crude liquidity proxy. The high and low do not reveal spread, queue position, latency or adverse selection. Prices follow open → nearer extreme → farther extreme → close. The venue uses the default 10% bar-volume share, limit-touch probability 1, zero latency, zero random slippage and seed 2025. The 7.5/10 bp fee pair is an illustrative scenario. The equal-fee control isolates the discount.
- Data quality matters twice. The strategy can ignore a duplicate, but the venue may already have replayed the candle against a resting quote. A deliberately duplicated feed moved fills earlier in a separate test. The input script below rejects duplicates and gaps.
- A gap, unavailable cash, a rejected or delayed cancel, partial execution or the end of the schedule can leave a mandate incomplete. Inventory remains exposed until sold. The code assumes a dedicated spot replay from cash and no mid-parent restart. Its weekly inventory risk dominates some execution improvements. This one year cannot establish a predictable savings rate.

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
    "ETHUSDT": "7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d",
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

The simulated ETHUSDT pair uses a 0.01 USDT tick, 0.0001 ETH lot and 5 USDT minimum. The metadata timestamps are pinned to the start of the sample. The CLI supplies the shared Engine assemblies.

```bash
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
  "makerFee": 0.00075,
  "takerFee": 0.001,
  "eventTime": 1735689600000000000,
  "createdTime": 1735689600000000000
}
JSON

example=examples/community/slx202-adaptive-liquidity-twap-execution
dotnet restore src/Bytex.Cli
bytex() { dotnet run --project src/Bytex.Cli --no-restore -- "$@"; }

bytex catalog add-instrument --path ./catalog --file ETHUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file ETHUSDT-2025-1h.csv \
  --instrument bx-market:v2/BINANCE/ETHUSDT --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider
dotnet build "$example/Slx202AdaptiveLiquidityTwap.csproj" -c Release --nologo --verbosity minimal -warnaserror
plugins="$example/bin/Release/net10.0"
bytex --plugins "$plugins" backtest --config "$example/backtest.json" --output ./reports
bytex --plugins "$plugins" backtest --config "$example/backtest.json" --output ./repeat
```

### Optional controls

After the main run, use the same catalog and plugin to test the other three policies.

```bash
python3 - <<'PY'
import json
from pathlib import Path

source = Path("examples/community/slx202-adaptive-liquidity-twap-execution/backtest.json")
for mode in ("marketOnly", "equalFees", "alwaysQuote"):
    cfg = json.loads(source.read_bytes())
    settings = cfg["strategies"][0]["payload"]
    if mode == "marketOnly":
        settings["passiveEnabled"] = False
    elif mode == "equalFees":
        cfg["venues"][0]["fees"] = {"mode": "custom", "maker": 0.001, "taker": 0.001}
    else:
        settings.update(shockRatio=5, thinVolumeRatio=0.01)
    Path(mode + ".json").write_text(json.dumps(cfg), encoding="utf-8")
PY
for mode in marketOnly equalFees alwaysQuote; do
  bytex --plugins "$plugins" backtest --config "$mode.json" --output "./$mode"
done
```

### Compare the evidence

Compare raw bytes after deleting only the three top-level wall-clock lines. The two local results must match exactly. The additional pinned digest uses LF for portability between checkouts. No JSON is re-serialized or sorted.

```bash
python3 - <<'PY'
import hashlib
import re
from pathlib import Path

run = "slx202-adaptive-liquidity-twap-execution"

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
    if hashlib.sha256(lf).hexdigest() != "9f7d7bca732184257be3ef01d10bea7ec4f5b3f4e5bee78a4cdc7fb526aa5ce4":
        raise ValueError("Unexpected report contents")
PY
```
