# Inventory-bounded BTC dislocation trading

**Binance BTCUSDT and OKX BTC-USDT · spot · 4-hour bars · 2024–2025**

Two cash accounts build small BTC inventories. A widening price gap shifts the desired inventory toward the cheaper venue and away from the dearer venue. Resting orders compete for fills on each book independently. The sum of the two normal targets is fixed, but actual combined exposure floats as fills arrive.

**Did the signal help?** The [active run](result.json) made 3,349.29023770 USDT. Keeping the same initial accumulation and final sale with `useSpread = false` made **3,600.31910360 USDT** on ten fills. The active rule lagged by **251.02886590 USDT**. Of that shortfall, 175.17576590 was extra fees and 75.85310000 was worse pre-fee cash flow. A rising BTC price made holding inventory lucrative on this path.

## Execution and attribution

The [unaltered Engine result](result.json) covers **8,772 bar events** from 2024-01-01 04:00 to 2026-01-01 00:00 UTC inclusive. Each feed has 4,386 closes spaced 4 hours apart. All fills are simulated on real exchange candles.

| Measure | Value |
| --- | ---: |
| Starting USDT | 100,000.00 |
| Ending USDT | 103,349.29023770 |
| Net P&L, USDT | +3,349.29023770 |
| Commissions, USDT | 184.59206230 |
| Maximum sampled drawdown, USDT | 3,474.98312880 |
| Maximum sampled drawdown, % | 3.26644713 |
| Orders / fills | 384 / 258 |
| Closed / open positions | 2 / 0 |
| Winning / losing / flat closes | 2 / 0 / 0 |
| Faulted strategies / liquidations | 0 / 0 |

The [configuration](backtest.json) uses netting, the OHLC path, zero added latency, seed 101, available-size fills capped at 1% of bar volume, no fills on an exact limit touch and one adverse tick on market orders. No fill reached the participation cap. Commissions settle in USDT. The Engine samples equity once per timestamp after all feeds have updated. Intrabar losses can be larger. The cutoff belongs to the strategy and `closePositionsAtEnd` is false. No parameter overrides or performance-based selection of a test period were used.

Each venue starts with 50,000 USDT and zero BTC. One net position per venue survived until the scheduled unwind, so two winning positions summarize hundreds of inventory changes. No transfers, margin, borrowing or starting coin endowments enter the result.

| Venue | Submitted | Bid fills | Ask fills | Canceled | Replaced | Withdrawn | Peak BTC |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Binance | 191 | 64 | 61 | 66 | 34 | 32 | 0.05 |
| OKX | 193 | 68 | 65 | 60 | 32 | 28 | 0.05 |
| Total | 384 | 132 | 126 | 126 | 66 | 60 | — |

All 258 fills were makers. Replaced means a canceled quote followed by a fresh order on the same book at the same decision time. All 66 were triggered by price drift. The other 60 orders were withdrawn when no quote was needed. The original canceled quotes represented 55,565.5434 USDT on Binance and 47,105.2840 USDT on OKX. The **new** replacement quotes totaled 29,091.6281 and 24,498.6760 USDT respectively. These are submitted notionals. The turnover below counts executions only.

| USDT | Binance | OKX | Combined |
| --- | ---: | ---: | ---: |
| Executed turnover | 99,093.60390000 | 106,873.07300000 | 205,966.67690000 |
| Sales less purchases | 1,828.69930000 | 1,705.18300000 | 3,533.88230000 |
| Bid fees | 48.63245230 | 42.06715600 | 90.69960830 |
| Ask fees | 50.46115160 | 43.43130240 | 93.89245400 |
| Total fees | 99.09360390 | 85.49845840 | 184.59206230 |
| Net P&L | **1,729.60569610** | **1,619.68454160** | **3,349.29023770** |

The frozen maker/taker assumptions are 10/10 bp for [Binance](https://www.binance.com/en/fee/trading) and 8/10 bp for [OKX](https://www.okx.com/en-us/help/trading-fee-rules-faq-eea). They are modeling inputs, independent of the reviewer's tier or region. Price and BTC increments are 0.01 and 0.00001 on Binance, 0.1 and 0.00000001 on OKX.

Engine 1.0.3 reserves the 8 bp maker fee for post-only OKX bids. Using the maker rate in place of the 10 bp taker rate changed the free and locked USDT amounts in 101 account snapshots. Total cash, fills and final balances stayed the same.

## How a quote is chosen

1. [Wait for matching closes](SynchronizedBars.cs) and process each positive final timestamp once. Missing a peer resets the model on resumption. No target uses a stale peer. During the 72-bar warm-up the only permitted quotes reduce inventory.
2. [Measure the spread](SpreadBook.cs) in basis points as `20,000 × (B − O) / (B + O)` using the Binance and OKX closes. Take the residual from the **previous** mean and divide by the larger of the previous standard deviation and 0.5 bp. After quote decisions update the mean by `λ × residual` and variance by `(1 − λ) × (old variance + λ × residual²)` with λ = 0.04. Initialize at the first spread with zero variance.
3. Depart from 0.04 BTC per book when `|z| ≥ 2` and the residual exceeds the absolute maker-rate difference of 2 bp in magnitude. Shift one 0.01 BTC clip toward the cheaper venue, or two clips at `|z| ≥ 4`. Release when the signed score retreats to 0.5, flips sign without a fresh signal, or goes three observations without renewal. Local normal targets range from 0.02 to 0.06 BTC. The fee difference is a dislocation filter. The gap itself often falls short of the two execution fees.
4. [Reconcile local inventory](BtcArbStrategy.cs) in at most one clip per book per close with a quarter-clip tolerance. Let `m` be the local maker rate, `a` the prior EW mean of absolute four-hour fractional returns at the same λ, and `k` the deviation from 0.04 BTC divided by 0.02 BTC, clipped to ±1. Start from `max(2m + 0.0002, m + 0.4a)`. Multiply by `1 + k/2` for bids or `1 − k/2` for asks, floored at `m`. This makes it harder to add BTC on an already full book. Round away from the local close. Check free cash including fees or free BTC, a 10 USDT minimum and the 0.06 BTC cap. Offers are reduce-only.
5. Leave a quote resting unless the target changes side or quantity, the price drifts at least the greater of two ticks and a quarter of the new offset, or three bars pass. Withdraw orders when the gap to target vanishes. Require cancellation confirmation before replacement. Resting orders first encounter the next local OHLC path.
6. At 2025-12-29 00:00 UTC both targets become zero. Offer the full remainder one tick above the local close. From 2025-12-31 00:00 UTC, cancel and use market reductions if necessary. Both books actually sold out on the first subsequent four-hour bar, without the market fallback.

[verify.py](verify.py) replays each quote decision from independently reconstructed statistics. It checks future-bar trade-throughs, quote lifetimes, replacement causes, rounded prices, BTC balances and commissions. Joining fills by `clientOrderId` avoids collisions between venue-local trade IDs. Reversing the input streams preserved orders and equity and permuted some tied rows. A shorter replay through 2025-01-01 00:00 UTC preserved all 156 fills and equity points up to that time. Doubling execution fees while leaving quoting assumptions fixed reduced net P&L to 3,164.69817540 USDT.

## What can go wrong

- The closing trades on two exchanges need not be simultaneous. A gap in four-hour candles offers weak evidence of an executable cross-venue arbitrage.
- The two fills are independent. BTC risk can dominate the outcome while a lagging book waits for its fill. A venue outage can strand inventory even when the other book is flat.
- An OHLC trade-through says little about the queue, latency, adverse selection or the distribution of liquidity within the candle. A cancel can race a fill in production.
- This research example assumes dedicated accounts and uninterrupted replay. It has no live restart reconciliation. The inventory-only comparison is critical to interpreting the positive result.

## Reproduce on BYTEX Engine 1.0.3

Use the repository root with this directory present and the Engine pinned to [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e). Use a .NET 10 SDK and Python 3.11+ with assertions enabled, no additional Python packages. In one Bash session, start without `catalog` or `reports`. The submitted run used .NET SDK 10.0.405 on Windows.

### Download, verify and import

The public sources are [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints) and [OKX history candles](https://www.okx.com/docs-v5/en/#rest-api-market-data-get-candlesticks-history). No account key is needed. The script keeps the exchange decimal strings, checks the entire UTC grid, writes ASCII with CRLF and verifies **both** SHA-256 hashes per series. Adding 14,400,000 milliseconds to each opening timestamp gives the exclusive close. Only these close-stamped files enter the catalog. A changed response fails verification. The instrument definitions freeze tick sizes, quantity increments and fees for this experiment.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
example=examples/community/slx202-cross-venue-btc-statarb-rebalancer
tmp=$(mktemp -d)
dotnet restore tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj
dotnet build src/Bytex.Cli --no-restore
cli=src/Bytex.Cli/bin/Debug/net10.0/bytex.dll
python - "$tmp" <<'PY'
import sys, csv, hashlib, io, json, time
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen

out = Path(sys.argv[1])

def request(url, **params):
    req = Request(url + "?" + urlencode(params), headers={"User-Agent": "BYTEX-research/1.0"})
    for retry in range(5):
        try:
            with urlopen(req, timeout=45) as response:
                return json.load(response)
        except (OSError, ValueError):
            if retry == 4:
                raise
            time.sleep(2 ** retry)

def klines(url, symbol):
    cursor = start
    while cursor < end:
        page = request(url, symbol=symbol, interval=interval, startTime=cursor,
                       endTime=end-1, limit=1000)
        if not isinstance(page, list) or not page:
            raise ValueError((symbol, cursor, page))
        for bar in page:
            if bar[0] != cursor or bar[6] != cursor + step - 1:
                raise ValueError(("Unexpected open or end", cursor))
            yield [cursor, *bar[1:6]]
            cursor += step

def history(symbol):
    cursor = end
    while cursor > start:
        page = request("https://www.okx.com/api/v5/market/history-candles",
                       instId=symbol, bar="4H", after=cursor, limit=300)
        if page["code"] != "0" or not page["data"]:
            raise ValueError(page)
        for bar in page["data"]:
            if int(bar[0]) >= cursor or bar[8] != "1":
                raise ValueError(("Invalid or unfinished candle", bar))
            if int(bar[0]) >= start:
                yield [int(bar[0]), *bar[1:6]]
        cursor = min(int(b[0]) for b in page["data"])
        time.sleep(0.25)

def verify(name, bars, open_sha, close_sha):
    rows = sorted(bars)
    if [b[0] for b in rows] != list(range(start, end, step)):
        raise ValueError(name + " has missing, duplicate or unexpected observations")
    for delta, expected in ((0, open_sha), (step, close_sha)):
        buf = io.StringIO(newline="")
        writer = csv.writer(buf, lineterminator="\r\n")
        writer.writerow("timestamp open high low close volume".split())
        writer.writerows([t + delta, *values] for t, *values in rows)
        data = buf.getvalue().encode("ascii")
        actual = hashlib.sha256(data).hexdigest()
        print(name, len(rows), "close" if delta else "open", actual)
        if actual != expected:
            raise ValueError("Exchange revision or different CSV formatting")
        (out / (name if delta else "open-" + name)).write_bytes(data)

start, end, step, interval = 1704067200000, 1767225600000, 14400000, "4h"
verify("binance-spot-BTCUSDT-4h-2024-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "BTCUSDT"),
       "15f555240d6921f29fb5ee9b23d1321b2007c714dc9d41cde5d8a1343b8e86b8",
       "c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0")
verify("okx-spot-BTC-USDT-4h-2024-2025.csv",
       history("BTC-USDT"),
       "c3747251f4d0f4dae0a3c1c4f4d1598f3605724981d38a197f5d1814df597b3a",
       "9f9330efa3ddf13ae6ac0a96e6de9de8f4d82e38ae81b4dea25e22368a6aafe6")

(out / "BTCUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","multiplier":"1","lotSize":"0.00001","maxQuantity":"9000.00000","minQuantity":"0.00001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")

(out / "BTC-USDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/OKX/BTC-USDT","rawSymbol":"BTC-USDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":1,"sizePrecision":8,"priceIncrement":"0.1","sizeIncrement":"0.00000001","multiplier":"1","lotSize":"0.00000001","maxQuantity":"9999999999.00000000","minQuantity":"0.00001000","maxNotional":"20000000.00000000 USDT","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.0008,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/BTCUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-BTCUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/BTCUSDT" \
  --candle-series "bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/BTC-USDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/okx-spot-BTC-USDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/OKX/BTC-USDT" \
  --candle-series "bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider"
```

### Run twice and audit

```bash
dotnet build "$example/Slx202CrossVenueBtcArb.csproj" -o "$tmp/plugins"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output "$tmp/repeat"
python "$example/verify.py" "$tmp" ./reports "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

[verify.py](verify.py) compares the two new reports byte for byte after deleting only `runStarted`, `runFinished` and `elapsedSeconds`. It permits a line-ending conversion only for the comparison with the saved report. Both Engine 1.0.3 runs used the close-stamped CSVs verified against the hashes above and matched. The SHA-256 after excluding the three lines was `9b7f102acfdfb8da0186b95531e409c9fd7e3e49fbb241abfecc5ffb1771763b` with CRLF and `780ac3359765394fbf2817b5d9f3937278b64e37cb9e2f10367f28f528cd396e` with LF. The saved file keeps the timing fields. The plugin compiled with zero warnings or errors and the filtered suite passed all 22 tests.

### Repeat the inventory-only and fee controls

These use separate reports. The fee experiment deliberately leaves the fee inputs to the quote model unchanged.

```bash
python - "$example" "$tmp" <<'PY'
import json, subprocess, sys
from pathlib import Path
example, tmp = map(Path, sys.argv[1:])
for mode in ("inventory", "double"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    if mode == "inventory":
        cfg["strategies"][0]["payload"]["useSpread"] = False
    else:
        for v in cfg["venues"]:
            for key in ("maker", "taker"):
                v["fees"][key] *= 2
    path = tmp / (mode + ".json")
    path.write_text(json.dumps(cfg), encoding="ascii")
    subprocess.run(["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll",
                    "--plugins", tmp / "plugins", "backtest", "--config", path,
                    "--output", tmp / mode], check=True)
PY
```
