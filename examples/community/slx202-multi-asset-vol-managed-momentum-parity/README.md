# Four-asset momentum with managed portfolio variance

**Binance spot · BTCUSDT, ETHUSDT, SOLUSDT and LINKUSDT · 4h · 2024–2025**

The portfolio gives each coin a share of capital inversely proportional to its estimated variance. A trend test can send some or all of that share to cash. Covariance then determines how much of the remaining basket to own. A drawdown rule scales the whole book, and a trading band limits turnover.

The [reported run](result.json) made **9,470.87143484 USDT**. It earned 12,338.15023626 USDT through the 2025-01-01 00:00 UTC close and lost 2,867.27880142 USDT over the remaining year. The second period continued with the same holdings, covariance and high-water mark.

## What changed when risk controls were removed?

Each row below is a separate Engine replay on exactly the same four streams. Turnover is the sum of unsigned fill notionals, counting purchases and sales. All monetary amounts are USDT.

| Trading band | Drawdown throttle | Fills | Turnover | Fees | Net P&L | Max drawdown |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| On | On | 941 | 3,537,661.00403610 | 3,537.66100406 | 9,470.87143484 | 15.25145204% |
| Off | On | 1,431 | 4,263,185.08969610 | 4,263.18508963 | 10,070.67986147 | 15.44050741% |
| On | Off | 859 | 5,882,251.32241880 | 5,882.25132242 | 20,603.04743358 | 20.33766668% |
| Off | Off | 1,459 | 7,297,701.86707690 | 7,297.70186706 | 20,908.69306104 | 20.62088695% |

- With throttling enabled, the band removed **490 fills**, reduced turnover by **17.0184%** and saved **725.52408557 USDT** in fees. The changed exposure cost more than that saving. Net P&L was 599.80842663 USDT lower.
- With the band enabled, throttling reduced maximum drawdown by **5.0862 percentage points**. It also reduced net P&L by 11,132.17599874 USDT. The risk multiplier was below one on 603 of 701 allocation dates and reached its 0.25 floor. Changing that multiplier can prompt additional small trades.
- Doubling simulated fees while retaining the model's original purchase reserve gave 7,499.94715251 USDT net and a 15.78180672% maximum drawdown. The equity-dependent sizing makes this more than a subtraction of extra costs.

## Main replay

The [unaltered Engine result](result.json) covers **17,544 bar events** from 2024-01-01 04:00 to 2026-01-01 00:00 UTC inclusive. Each feed has 4,386 closes spaced 4 hours apart. All fills are simulated on real exchange candles.

| Measure | Value |
| --- | ---: |
| Starting USDT | 100,000.00 |
| Ending USDT | 109,470.87143484 |
| Net P&L, USDT | +9,470.87143484 |
| Commissions, USDT | 3,537.66100406 |
| Maximum sampled drawdown, USDT | 19,422.80580651 |
| Maximum sampled drawdown, % | 15.25145204 |
| Orders / fills | 941 / 941 |
| Closed / open positions | 117 / 0 |
| Winning / losing / flat closes | 46 / 71 / 0 |
| Faulted strategies / liquidations | 0 / 0 |

The [configuration](backtest.json) uses netting, the OHLC path, zero added latency, seed 101, available-size fills capped at 1% of bar volume, no fills on an exact limit touch and one adverse tick on market orders. No fill reached the participation cap. Commissions settle in USDT. The Engine samples equity once per timestamp after all feeds have updated. Intrabar losses can be larger. The cutoff belongs to the strategy and `closePositionsAtEnd` is false. No parameter overrides or performance-based selection of a test period were used.

A dedicated Binance cash account holds all four assets against shared USDT. The [spot fee assumption](https://www.binance.com/en/fee/trading) is 10 bp maker and 10 bp taker without discounts. Every fill took liquidity. BTC, ETH and SOL price ticks are 0.01 USDT and LINK uses 0.001. The respective quantity increments are 0.00001, 0.0001, 0.001 and 0.01 units.

| Asset | Fills | Traded USDT | Gross USDT | Fees USDT | Contribution after fees, USDT |
| --- | ---: | ---: | ---: | ---: | ---: |
| BTC | 320 | 1,795,877.17230310 | 3,196.98484190 | 1,795.87717229 | +1,401.10766961 |
| ETH | 229 | 899,079.53734300 | 6,440.70116700 | 899.07953738 | +5,541.62162962 |
| SOL | 214 | 439,118.74619000 | 2,105.83979000 | 439.11874619 | +1,666.72104381 |
| LINK | 178 | 403,585.54820000 | 1,265.00664000 | 403.58554820 | +861.42109180 |

All four contributions are signed sale proceeds less purchases and commissions. They sum to the realized change in cash because the ending inventories are zero.

## Decisions, in execution order

1. **Synchronize.** [Accept](SynchronizedBars.cs) a single positive final close per asset and timestamp. The [strategy](VolMomentumStrategy.cs) rebalances at 00:00 UTC from the **preceding 20:00 UTC panel**. Only cash and minimum-order checks see the execution marks. Each new 4h panel updates the model and post-trade equity after the orders for that timestamp. A gap clears the history and requests liquidation at the next complete panel. The equity peak survives.
2. **Estimate joint risk.** Starting from zero mean and covariance, update with each vector of four simple returns. For `d = return − old mean` and gain `a = 0.025`, update `mean ← mean + a d` and `C ← (1 − a) × (C + a d dᵀ)`. Wait for 169 consecutive panels. Each baseline sleeve is proportional to `1 / max(Cᵢᵢ, 0.000001)`, normalized over **all four assets**. These are inverse-variance weights. Correlations generally prevent equal marginal risk contributions.
3. **Apply the trend votes.** A nonpositive four-week return (168 bars) sends that sleeve to cash. Otherwise keep its full share if the one-week return (42 bars) is positive, half if it is not. There is no cross-sectional ranking or redistribution of inactive shares.
4. **Size the portfolio.** With surviving weights `w`, annualized joint variance is `V = 2,190 × wᵀ C w`. The [risk calculation](RiskBudget.cs) multiplies each sleeve by `min(0.90, 0.35² / V)`, caps each resulting weight at 35% and leaves excess in cash. A nonpositive variance gives cash. This adapts [Moreira and Muir's inverse-variance timing](https://www.nber.org/papers/w22208). The 35% reference is a scale constant, with no guarantee of 35% realized volatility. The inverse-variance factor was below the 0.90 ceiling on 155 nonzero-risk allocation dates.
5. **Throttle.** Mark USDT plus owned units at each matched close, including fees. The multiplier is one through 5% drawdown from the running peak, falls linearly to 0.25 at 15%, and then stays at 0.25 until recovery. Apply it to the target and name cap. A nonzero floor leaves a path to recovery.
6. **Trade to the nearest edge.** For a positive throttled target `t` and multiplier `b` the half-width is `0.01 × (1 + 2t) × b`. Bound the interval by zero and the throttled 35% name cap. Keep existing units inside it. Outside, move just to the nearest boundary. A zero target exits completely. Round down to the lot. Clear target dust below 25 USDT and skip other changes below 25 USDT, both at the prior mark. The replay found 522 nonzero-target sleeves inside their bands.
7. **Execute.** Sell reductions first, then buy from confirmed free cash after reserving 5% of prior equity. For buys allow one tick and the taker fee and recheck a 10 USDT minimum. Use IOC market orders for routine changes. Trade in BTC, ETH, SOL, LINK order within each side. From 2025-12-31 00:00 UTC, close all remaining positions. Caps constrain planned allocations. Drift and execution prices can change realized weights.

[verify.py](verify.py) derives covariance independently from exponential raw second moments and means, replays the lot-rounded orders, and checks cash plus inventory against every one of the 4,386 reported equity points. Reversing the four input feeds preserved orders, fills and equity. A replay ending at the 2025 boundary reproduced all 540 fills and equity through that timestamp. Removing a BTC observation forced a new warm-up before any further buys.

## What can go wrong

- Inverse variance concentrates capital in whichever asset has recently been quiet. A sudden rise in joint volatility can arrive before the daily resize. The drawdown rule cannot guarantee a maximum loss.
- A long drawdown can keep exposure small well into a recovery. The control runs show the cost. One winning position earned more than this entire portfolio's net P&L.
- The four surviving assets are a fixed research universe. There is no delisting simulation, selection-bias correction, live position recovery or out-of-sample claim.
- OHLC fills ignore depth and most market impact. Changing fee tiers, partial fills, missing bars or a one-bar delay can alter the subsequent high-water mark and every later allocation.

## Reproduce on BYTEX Engine 1.0.1

Use the repository root with this directory present and the Engine pinned to [`0cc833dadc17d5e616a2109f1c7f184541184ab8`](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8). Use a .NET 10 SDK and Python 3.11+ with assertions enabled, no additional Python packages. In one Bash session, start without `catalog` or `reports`. The submitted run used .NET SDK 10.0.405 on Windows.

### Download, verify and import

The public sources are [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints). No account key is needed. The script keeps the exchange decimal strings, checks the entire UTC grid, writes ASCII with CRLF and verifies **both** SHA-256 hashes per series. Adding 14,400,000 milliseconds to each opening timestamp gives the exclusive close. Only these close-stamped files enter the catalog. A changed response fails verification. The instrument definitions freeze tick sizes, quantity increments and fees for this experiment.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
example=examples/community/slx202-multi-asset-vol-managed-momentum-parity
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
verify("binance-spot-ETHUSDT-4h-2024-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "ETHUSDT"),
       "a886166d564fbad9e5be6efd3997d8a57f502a3f827451951c109eb31dc9c442",
       "f07f8062b407b988d1bf75ff5f5faa70e471598193d6834d8b316f38932317a5")
verify("binance-spot-SOLUSDT-4h-2024-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "SOLUSDT"),
       "fcc521850c278926414bc88198b93676e07092868ab6ab767d02030d9d7268d1",
       "da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54")
verify("binance-spot-LINKUSDT-4h-2024-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "LINKUSDT"),
       "b272295aa4cc43b78d00e2053ac98ae0421fc1c45fd715608f21f0011ad35335",
       "e57822fe3b52f03bcfcec267c0ea9dc95101da4cf5d0f33bf6ab865b55fa03fb")

(out / "BTCUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","multiplier":"1","lotSize":"0.00001","maxQuantity":"9000.00000","minQuantity":"0.00001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")

(out / "ETHUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/ETHUSDT","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":4,"priceIncrement":"0.01","sizeIncrement":"0.0001","multiplier":"1","lotSize":"0.0001","maxQuantity":"9000.0000","minQuantity":"0.0001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")

(out / "SOLUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/SOLUSDT","rawSymbol":"SOLUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"SOL","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":3,"priceIncrement":"0.01","sizeIncrement":"0.001","multiplier":"1","lotSize":"0.001","maxQuantity":"90000.000","minQuantity":"0.001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"10000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")

(out / "LINKUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/LINKUSDT","rawSymbol":"LINKUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"LINK","settlementCurrency":"USDT","isInverse":false,"pricePrecision":3,"sizePrecision":2,"priceIncrement":"0.001","sizeIncrement":"0.01","multiplier":"1","lotSize":"0.01","maxQuantity":"90000.00","minQuantity":"0.01","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"10000.000","minPrice":"0.001","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/BTCUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-BTCUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/BTCUSDT" \
  --candle-series "bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-ETHUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/SOLUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-SOLUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/SOLUSDT" \
  --candle-series "bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/LINKUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-LINKUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/LINKUSDT" \
  --candle-series "bx-candle:v2/BINANCE/LINKUSDT/hour/4/last/provider"
```

### Run twice and audit

```bash
dotnet build "$example/Slx202VolManagedMomentum.csproj" -o "$tmp/plugins"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output "$tmp/repeat"
python "$example/verify.py" "$tmp" ./reports "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

[verify.py](verify.py) compares the two new reports byte for byte after deleting only `runStarted`, `runFinished` and `elapsedSeconds`. It permits a line-ending conversion only for the comparison with the saved report. Both local runs and a fresh import from public downloads matched. The SHA-256 after excluding the three lines was `7c1e49cd7514288f9ab33e5b20e511e7aa954cb1a0e5f668236966bb1fbc0e45` with CRLF and `dd7e969a76632928211aa17a733bbf17798da3e1338bba112bee7f4f42a6a616` with LF. The saved file keeps the timing fields. The plugin compiled with zero warnings or errors and the filtered suite passed all 22 tests.

### Run the comparison portfolios

```bash
python - "$example" "$tmp" <<'PY'
import json, subprocess, sys
from decimal import Decimal as D
from pathlib import Path
example, tmp = map(Path, sys.argv[1:])
for label in ("no-band", "no-throttle", "neither", "double"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    settings = cfg["strategies"][0]["payload"]
    if label in ("no-band", "neither"):
        settings["buffer"] = 0
    if label in ("no-throttle", "neither"):
        settings["throttle"] = False
    if label == "double":
        cfg["venues"][0]["fees"].update(maker=0.002, taker=0.002)
    path = tmp / (label + ".json")
    path.write_text(json.dumps(cfg), encoding="ascii")
    subprocess.run(["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll", "--plugins",
                    tmp / "plugins", "backtest", "--config", path, "--output", tmp / label],
                   check=True)
    result = tmp / label / cfg["engine"]["runId"] / "result.json"
    r = json.loads(result.read_bytes(), parse_float=D)
    assert not r["faultedStrategies"] and not r["trades"]["openPositions"]
    c = next(c for c in r["currencies"] if c["currency"] == "USDT")
    turnover = sum(D(f["lastQty"]) * D(f["lastPx"]) for f in r["fills"])
    print(label, len(r["fills"]), turnover, c["totalCommissions"], c["totalPnl"], c["maxDrawdownPercent"])
PY
```
