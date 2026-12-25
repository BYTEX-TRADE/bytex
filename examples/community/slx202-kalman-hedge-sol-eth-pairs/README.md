# Kalman SOL/ETH relative-value pairs

**Binance spot · 4-hour bars · 2024–2025**

A surprise in SOL relative to ETH changes the allocation of a fully funded basket. The [two-state filter](HedgeFilter.cs) forecasts log SOL from log ETH. The [strategy](KalmanStrategy.cs) leans toward the cheaper leg, then sells both when the discrepancy subsides or the model becomes unreliable.

This is a test of a **long-only translation** of a pairs signal. Both assets remain long. The hedge ratio controls the change from a reference allocation, so common market risk remains. The distinction matters here. Although 28 of 34 baskets exited through the reversion rule, just 11 made money after fees. The worst basket lost 1,276.12837663 USDT and the best earned 439.69942270 USDT.

## What the replay earned and paid

The [unaltered Engine result](result.json) covers **8,772 bar events** from 2024-01-01 04:00 to 2026-01-01 00:00 UTC inclusive. Each feed has 4,386 closes spaced 4 hours apart. All fills are simulated on real exchange candles.

| Measure | Value |
| --- | ---: |
| Starting USDT | 100,000.00 |
| Ending USDT | 94,252.93785511 |
| Net P&L, USDT | -5,747.06214489 |
| Commissions, USDT | 562.02052689 |
| Maximum sampled drawdown, USDT | 6,362.92689605 |
| Maximum sampled drawdown, % | 6.32398767 |
| Orders / fills | 136 / 136 |
| Closed / open positions | 68 / 0 |
| Winning / losing / flat closes | 26 / 42 / 0 |
| Faulted strategies / liquidations | 0 / 0 |

The [configuration](backtest.json) uses netting, the OHLC path, zero added latency, seed 101, available-size fills capped at 1% of bar volume, no fills on an exact limit touch and one adverse tick on market orders. No fill reached the participation cap. Commissions settle in USDT. The Engine samples equity once per timestamp after all feeds have updated. Intrabar losses can be larger. The cutoff belongs to the strategy and `closePositionsAtEnd` is false. No parameter overrides or performance-based selection of a test period were used.

Each of the 34 baskets generated two buys and two sales. The position count is per asset. Both instruments use a 0.01 USDT tick. The SOL lot is 0.001 and the ETH lot 0.0001. A single Binance cash account starts in USDT. The [regular Binance spot assumption](https://www.binance.com/en/fee/trading) is 10 bp maker and 10 bp taker, without discounts. All executions took liquidity.

| Leg | Fills | Traded USDT | Before fees, USDT | Fees, USDT | Net, USDT |
| --- | ---: | ---: | ---: | ---: | ---: |
| SOL | 68 | 227,075.08813000 | −3,762.91731000 | 227.07508813 | −3,989.99239813 |
| ETH | 68 | 334,945.43878000 | −1,422.12430800 | 334.94543876 | −1,757.06974676 |

The two legs lost 5,185.04161800 USDT before commissions. Even free execution at these fill prices would have lost money. A separate run doubling both fee rates ended at a net loss of 6,309.08267183 USDT.

## Filter and trade clock

1. [Synchronize](SynchronizedBars.cs) the two final, positive 4h closes by event timestamp. Drop revisions, duplicates and stale updates. A gap discards the pending signal, exits inventory on the next complete frame and starts a fresh 120-bar warm-up.
2. Anchor each series to its first price. Set `x = ln(ETH / ETH₀)`, `y = ln(SOL / SOL₀)`. The model is `y = α + βx + ε`, with random-walk intercept and slope. Initial state is (0, 1), initial covariance is diag(0.0004, 0.04). Each 4h step adds `Q = diag(0.000025, 0.000025)`. The observation variance `R = 0.0004` represents a 2% log-price error. The process standard deviations are 0.005 each. Centering avoids letting an arbitrary quote unit magnify the slope noise.
3. With `H = [1, x]`, predict `P⁻ = P + Q` and `S = H P⁻ Hᵀ + R`. Freeze the prior slope, its standard error, the prior shock measure and `z = (y − α − βx) / √S`. Then update the state with `K = P⁻ Hᵀ / S` times the raw innovation. The Joseph covariance update maintains symmetry. The risk measure starts at one and updates as `0.94 × previous + 0.06 × z²`. It estimates the second moment of standardized innovations around the model's assumed zero mean.
4. The decision and the lot-rounded sizes for execution at close **t** use the forecast from **t−1**. Its parameters came from **t−2** or earlier. Only the minimum order and cash preflight use execution-time marks. Market orders fill one adverse tick from the new close. No current candle extremum triggers these orders.
5. Open when `2 ≤ |z| < 4`, the prior shock measure is below 3, and `2 × SE(β) < β ≤ 3`. Set `u = −sign(z) × 0.30 / max(1, β)`. Allocate fractions `0.35 + u` and `0.35 − βu` of 12,000 USDT to SOL and ETH. Relative to the two reference sleeves the dollar changes are proportional to `(1, −β)`. Each sleeve lies between 5% and 65% and total planned capital is bounded by the budget. Price movement before execution can change actual cost. Check both trades for 10 USDT minimum and require 1% free-cash headroom.
6. Hold the original lots. Sell both after a return through the near edge of the ±0.4 band, a jump to `|z| ≥ 4`, prior shock measure ≥ 3, invalid beta confidence, or 18 held bars. From 2025-12-31 00:00 UTC onward, reduce only. An orphaned leg triggers liquidation at the next matched decision. Outstanding orders block new entries.

### How much did beta move?

Across 4,258 usable one-step forecasts before the cutoff, mean beta was **0.88931131**, spanning **0.65690752 to 1.20994066**. Over 4,257 changes the mean signed drift was **+0.00002179** per 4h step and the mean absolute change was **0.00249805**. There were 13 SOL tilts and 21 ETH tilts. Five baskets exited on excess innovation variance and one on an extreme innovation. The other 28 met the reversion rule. No time or terminal liquidation was needed.

[The independent test](verify.py) uses Python decimal logarithms and the direct rank-one covariance subtraction. It checks all signal times, sides, lot quantities, slipped prices and per-fill fees. Reversing the two data streams preserved orders, fills and equity. A run truncated at 2025-01-01 00:00 UTC reproduced all 96 fills and the equity history through that boundary. Removing the SOL candle at the first entry prevented the trade and forced a new warm-up.

## What can go wrong

- A changing intercept can absorb a divergence. The innovation can return to zero while both longs lose money. A moving beta gives no proof of cointegration.
- Signs and sizes are deliberately delayed by four hours. A reversal can finish before entry, and the variance alarm can react after a price shock. Neither exit is a guaranteed loss limit.
- These orders are separate. A missing feed or partial execution could leave a single leg exposed. The simulation does not model outages, a full order book, impact or live restart recovery.
- Only 34 baskets are observed. This is one historical experiment with round-number risk assumptions. It supplies no out-of-sample evidence of an edge.

## Reproduce on BYTEX Engine 1.0.1

Use the repository root with this directory present and the Engine pinned to [`0cc833dadc17d5e616a2109f1c7f184541184ab8`](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8). Use a .NET 10 SDK and Python 3.11+ with assertions enabled, no additional Python packages. In one Bash session, start without `catalog` or `reports`. The submitted run used .NET SDK 10.0.405 on Windows.

### Download, verify and import

The public sources are [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints). No account key is needed. The script keeps the exchange decimal strings, checks the entire UTC grid, writes ASCII with CRLF and verifies **both** SHA-256 hashes per series. Adding 14,400,000 milliseconds to each opening timestamp gives the exclusive close. Only these close-stamped files enter the catalog. A changed response fails verification. The instrument definitions freeze tick sizes, quantity increments and fees for this experiment.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
example=examples/community/slx202-kalman-hedge-sol-eth-pairs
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
verify("binance-spot-SOLUSDT-4h-2024-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "SOLUSDT"),
       "fcc521850c278926414bc88198b93676e07092868ab6ab767d02030d9d7268d1",
       "da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54")
verify("binance-spot-ETHUSDT-4h-2024-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "ETHUSDT"),
       "a886166d564fbad9e5be6efd3997d8a57f502a3f827451951c109eb31dc9c442",
       "f07f8062b407b988d1bf75ff5f5faa70e471598193d6834d8b316f38932317a5")

(out / "SOLUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/SOLUSDT","rawSymbol":"SOLUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"SOL","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":3,"priceIncrement":"0.01","sizeIncrement":"0.001","multiplier":"1","lotSize":"0.001","maxQuantity":"90000.000","minQuantity":"0.001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"10000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")

(out / "ETHUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/ETHUSDT","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":4,"priceIncrement":"0.01","sizeIncrement":"0.0001","multiplier":"1","lotSize":"0.0001","maxQuantity":"9000.0000","minQuantity":"0.0001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/SOLUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-SOLUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/SOLUSDT" \
  --candle-series "bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-ETHUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider"
```

### Run twice and audit

```bash
dotnet build "$example/Slx202KalmanSolEthPairs.csproj" -o "$tmp/plugins"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output "$tmp/repeat"
python "$example/verify.py" "$tmp" ./reports "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

[verify.py](verify.py) compares the two new reports byte for byte after deleting only `runStarted`, `runFinished` and `elapsedSeconds`. It permits a line-ending conversion only for the comparison with the saved report. Both local runs and a fresh import from public downloads matched. The SHA-256 after excluding the three lines was `e64633ec8bef1fa35303f6621d6016a4d340518d2b71c7794df9cbbff8fe16fe` with CRLF and `f30201ecd73a35fb98a7ea1b770160c92b84b1ef082bcf51f66bb0254932fe3a` with LF. The saved file keeps the timing fields. The plugin compiled with zero warnings or errors and the filtered suite passed all 22 tests.
