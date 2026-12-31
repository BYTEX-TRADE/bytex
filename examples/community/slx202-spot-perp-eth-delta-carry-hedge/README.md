# ETH spot and perpetual delta carry

**Binance spot and USD-M · hourly · calendar 2025**

Buy spot ETH and sell the same number of linear ETHUSDT perpetual units when the premium is unusually rich. Hold for convergence, with a separate risk limit on the number of ETH still exposed. Both legs trade. The [plugin](DeltaCarryStrategy.cs) uses a cash book named `BINANCE` and a separate 1× margin book named `BINANCEUSDM`, an Engine venue alias for Binance USD-M. Each starts with 50,000 USDT. No collateral moves between them.

**One missed exit dominated this replay.** On 1 April the spot sale filled and the perpetual buy did not. The market order that covered the remaining short cost far more than the expected spread gain. Six of nine pairs were profitable after fees, yet the complete sample lost money.

**There is no funding income in this result.** These two trade-price OHLCV series include no historical funding schedule, rates, index or mark-price feed. The margin simulator supports funding but the saved `funding` array is empty. “Carry” here refers to holding a hedged basis position. Actual funding payments in either direction, collateral yield and interest are omitted.

## Results

The [unaltered Engine result](result.json) covers **17,520 bar events** from 2025-01-01 01:00 to 2026-01-01 00:00 UTC inclusive. Each feed has 8,760 closes spaced 1 hour apart. All fills are simulated on real exchange candles.

| Measure | Value |
| --- | ---: |
| Starting USDT | 100,000.00 |
| Ending USDT | 99,896.15743275 |
| Net P&L, USDT | -103.84256725 |
| Commissions, USDT | 20.13226725 |
| Maximum sampled drawdown, USDT | 119.62128670 |
| Maximum sampled drawdown, % | 0.11961013 |
| Orders / fills | 37 / 36 |
| Closed / open positions | 18 / 0 |
| Winning / losing / flat closes | 9 / 9 / 0 |
| Faulted strategies / liquidations | 0 / 0 |

The [configuration](backtest.json) uses netting, the OHLC path, zero added latency, seed 101, available-size fills capped at 1% of bar volume, no fills on an exact limit touch and one adverse tick on market orders. No fill reached the participation cap. Commissions settle in USDT. The Engine samples equity once per timestamp after all feeds have updated. Intrabar losses can be larger. The cutoff belongs to the strategy and `closePositionsAtEnd` is false. No parameter overrides or performance-based selection of a test period were used.

Engine 1.0.3 reserves the 1.6 bp maker fee for post-only Binance spot bids. Using the maker rate in place of the 2.5 bp taker rate changed the free and locked USDT amounts in 9 account snapshots. Total cash, fills and final balances stayed the same.

### Basis capture and execution

For each opening and closing **decision** use the synchronized closing prices `S` and `F`. For matched size `q` the marked basis contribution in USDT is `q × [(F_in − S_in) − (F_out − S_out)]`. This is a price benchmark. Actual gross P&L uses all four fill prices, including the lagging hedge close. [verify.py](verify.py) reconstructs every decision and reconciles the following ledger.

| Component | USDT |
| --- | ---: |
| Change in the dollar spread at decision closes | +28.30913000 |
| Difference between actual fills and decision marks | −112.01943000 |
| Gross cash flow from actual fills | −83.71030000 |
| Paid commissions | −20.13226725 |
| Net P&L | **−103.84256725** |

The fees cost **4.622928 bp** of the 43,548.73656000 USDT of opening spot notional measured at decision closes. The ex-ante hurdle assumes four maker fills. Actual orders included taker exits and prices changed during the holds.

| Leg | Maker / taker fills | Maker fees | Taker fees | Gross P&L | Net P&L |
| --- | ---: | ---: | ---: | ---: | ---: |
| Spot | 15 / 3 | 11.92649530 | 3.13800754 | −4.58148000 | −19.64598284 |
| USD-M | 14 / 4 | 1.37466124 | 3.69310317 | −79.12882000 | −84.19658441 |

All monetary columns are USDT. Nine paired entries filled both legs. Six exits began on compression, two hit the time limit and one hit the volatility limit. The position count is per leg. Of 30 limit orders, 29 filled and one was canceled. Seven market orders filled. The April pair alone lost **111.25041299 USDT net**. A 3.085 ETH spot sale at 1,882.54 left the short to be bought at 1,917.90 after the passive bid missed. The candle cannot establish the precise intrahour duration of that exposure.

## Signal, hedging and controls

1. The [timestamp join](SynchronizedBars.cs) waits for both finished bars, ignoring revisions, duplicate timestamps and stale events. Gaps reset the history and trigger reductions on the next complete pair. The [history window](BasisWindow.cs) is updated only **after** the decision.
2. Compute the current premium `b = 10,000 × (F/S − 1)` in bp. The anchor and population standard deviation are from the **prior 72** hourly premiums. Volatility is the RMS of the prior 24 simple hourly spot returns. Require a positive premium, RMS below 1%, and `b − anchor` at least two standard deviations and strictly above the two-leg round-trip maker fee. The 3.6 bp hurdle applies to the **dislocation from the prior mean**. This mean can be negative. The nine qualifying entry gaps ranged from 3.76056 to 20.25940 bp.
3. **Fee assumption matters.** This is a research sleeve of a hypothetical desk already qualifying for VIP 8, without a BNB discount. The account in this simulation could not earn that tier on its own. The frozen [Binance spot](https://www.binance.com/en/fee/trading) maker/taker rates are 1.6/2.5 bp and [USD-M](https://www.binance.com/en/fee/futureFee) rates are 0.2/2.0 bp. These are scenario rates, not a claim about an individual account in 2025. With regular spot 10/10 bp and USD-M 2/5 bp, the consistent 24 bp passive hurdle produced **zero entries**. Repricing the original trades alone at regular rates cost 110.07199616 USDT and left −193.78229616 USDT net. That last comparison keeps the original signal fixed.
4. Allocate up to 6,000 USDT per leg, multiplied by `min(1, 0.006/RMS)`, using one at zero RMS. Divide by the larger of spot and the perpetual ask. Round down to 0.001 ETH, the coarser lot. Spot trades in increments of 0.0001 ETH. Check a 25 USDT minimum per leg and 1% free-cash headroom on each venue. Both tick sizes are 0.01 USDT.
5. Post a bid one tick below spot and an offer one tick above the perpetual. These orders are independent. After both next-hour paths match, cancel unfilled remainders. Evaluate actual long and short ETH units. If the absolute mismatch exceeds 2% of the larger inventory, reduce the heavy leg at market by the lot-rounded difference. If either common exposure or correction is too small to trade conservatively, close both. Matched linear units retain zero first-order ETH delta as prices move. Unnecessary notional rebalancing would create exposure.
6. When the premium falls to or below its trailing anchor, post reduce-only orders one tick from the respective closes for one hour. Cancel any remainder and market-close residual inventory. A prior RMS of at least 1.5%, 12 hours since the first fill, a data gap or the 2025-12-31 00:00 UTC cutoff calls for direct liquidation. Exits retry on fresh synchronized frames until flat. No new entry is attempted on a cleanup frame.

Reversing the feeds preserved the economics and equity curve. A run ending at 2025-07-01 00:00 UTC matched all eight fills and the complete equity history through that point. In a separate liquidity test the spot participation cap was 0.002% of hourly volume. On 1 April, 1.0573 ETH spot filled against a short of 3.085 ETH. A 2.027 ETH buy reduced the excess short to a sub-lot difference of 0.0007 ETH. That run had 15 volume-bounded fills and finished flat.

## What can go wrong

- Even when two makers fill on the same timestamp, the simulation cannot prove they filled simultaneously. A single unfilled order can overwhelm months of small spreads. No cross-venue atomicity or live recovery is assumed.
- This premium uses last trades on hourly bars. The tradable spread, queue depth and urgency of a margin call can all be different. There is no guaranteed exit price. Missing data delays risk assessment.
- Nine pairs are a small, clustered sample. The VIP schedule is a material eligibility assumption. An adverse funding payment, fee change, partial execution or liquidation on one book can change the result substantially.

## Reproduce on BYTEX Engine 1.0.3

Use the repository root with this directory present and the Engine pinned to [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e). Use a .NET 10 SDK and Python 3.11+ with assertions enabled, no additional Python packages. In one Bash session, start without `catalog` or `reports`. The submitted run used .NET SDK 10.0.405 on Windows.

### Download, verify and import

The public sources are [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints) and [Binance USD-M klines](https://developers.binance.com/docs/derivatives/usds-margined-futures/market-data/rest-api/Kline-Candlestick-Data). No account key is needed. The script keeps the exchange decimal strings, checks the entire UTC grid, writes ASCII with CRLF and verifies **both** SHA-256 hashes per series. Adding 3,600,000 milliseconds to each opening timestamp gives the exclusive close. Only these close-stamped files enter the catalog. A changed response fails verification. The instrument definitions freeze tick sizes, quantity increments and fees for this experiment.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
example=examples/community/slx202-spot-perp-eth-delta-carry-hedge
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

start, end, step, interval = 1735689600000, 1767225600000, 3600000, "1h"
verify("binance-spot-ETHUSDT-1h-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "ETHUSDT"),
       "cd103ed6aeef140ef786f5b8f5cd9abb706041fcae842df8a9d93753e17bdc74",
       "7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d")
verify("binance-usdm-ETHUSDT-1h-2025.csv",
       klines("https://fapi.binance.com/fapi/v1/klines", "ETHUSDT"),
       "373980b74e2eda9ee68bdd8345c7baed7a04529877320dda11589f59921f0bea",
       "c0085235ef12d28d8e4b93618c0666ea4e0b93f9e8ed320465a4e02dc467a782")

(out / "ETHUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/ETHUSDT","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":4,"priceIncrement":"0.01","sizeIncrement":"0.0001","multiplier":"1","lotSize":"0.0001","maxQuantity":"9000.0000","minQuantity":"0.0001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.00016,"takerFee":0.00025,"eventTime":0,"createdTime":0}',
    encoding="ascii")

(out / "ETHUSDT-PERP.json").write_text(
    '{"kind":"CryptoPerpetual","id":"bx-market:v2/BINANCEUSDM/ETHUSDT-PERP","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"swap","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":3,"priceIncrement":"0.01","sizeIncrement":"0.001","multiplier":"1","lotSize":"0.001","maxQuantity":"10000.000","minQuantity":"0.001","minNotional":"20.00000000 USDT","maxPrice":"306177.00","minPrice":"39.86","marginInit":0.05,"marginMaint":0.025,"marginSource":"venueWideDefault","makerFee":2e-05,"takerFee":0.0002,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-ETHUSDT-1h-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT-PERP.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-usdm-ETHUSDT-1h-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCEUSDM/ETHUSDT-PERP" \
  --candle-series "bx-candle:v2/BINANCEUSDM/ETHUSDT-PERP/hour/1/last/provider"
```

### Run twice and audit

```bash
dotnet build "$example/Slx202SpotPerpDeltaCarry.csproj" -o "$tmp/plugins"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output "$tmp/repeat"
python "$example/verify.py" "$tmp" ./reports "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

[verify.py](verify.py) compares the two new reports byte for byte after deleting only `runStarted`, `runFinished` and `elapsedSeconds`. It permits a line-ending conversion only for the comparison with the saved report. Both Engine 1.0.3 runs used the close-stamped CSVs verified against the hashes above and matched. The SHA-256 after excluding the three lines was `fd846fc23abfd51151b4ab8ad6f94ef7854d8d9ca972ca417f00057dd7fec36d` with CRLF and `993a3fa4f31717157bc4f2167dd15ecccbbcbd6ded0fa13d243eaae2a2cd7ac7` with LF. The saved file keeps the timing fields. The plugin compiled with zero warnings or errors and the filtered suite passed all 22 tests.

### Check fees and partial fills separately

Reprice only the fills, then change the **signal's** instrument fees as well in a fresh catalog. The last run keeps the original fee model and restricts spot capacity.

```bash
python - "$example" "$tmp" <<'PY'
import json, subprocess, sys
from pathlib import Path
example, tmp = map(Path, sys.argv[1:])
cli = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll"]
retail = tmp / "ordinary-catalog"
for mode in ("reprice", "ordinary", "capacity"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    if mode == "capacity":
        cfg["venues"][0]["barVolumeShare"] = 0.00002
    else:
        for i, (symbol, source, maker, taker) in enumerate([
            ("ETHUSDT", "spot", 0.001, 0.001), ("ETHUSDT-PERP", "usdm", 0.0002, 0.0005)
        ]):
            cfg["venues"][i]["fees"].update(maker=maker, taker=taker)
            if mode == "ordinary":
                row = cfg["data"][i]
                row["catalogPath"] = str(retail)
                inst = json.loads((tmp / (symbol + ".json")).read_bytes())
                inst.update(makerFee=maker, takerFee=taker)
                meta = tmp / ("ordinary-" + symbol + ".json")
                meta.write_text(json.dumps(inst), encoding="ascii")
                subprocess.run(cli + ["catalog", "add-instrument", "--path", retail, "--file", meta],
                               check=True)
                subprocess.run(cli + ["catalog", "import-csv", "--path", retail, "--kind", "bars",
                                      "--file", tmp / f"binance-{source}-ETHUSDT-1h-2025.csv",
                                      "--timestamp-format", "unix_ms", "--instrument", inst["id"],
                                      "--candle-series", row["candleSeries"]], check=True)
    path = tmp / (mode + ".json")
    path.write_text(json.dumps(cfg), encoding="ascii")
    subprocess.run(cli + ["--plugins", tmp / "plugins", "backtest", "--config", path,
                          "--output", tmp / mode], check=True)
    r = json.loads((tmp / mode / cfg["engine"]["runId"] / "result.json").read_bytes())
    assert not r["faultedStrategies"] and not r["trades"]["openPositions"]
    if mode == "ordinary":
        assert not r["fills"]
    if mode == "capacity":
        assert r["participation"]["boundedFills"] == 15
        assert any(f["side"] == "buy" and f["lastQty"] == "2.027"
                   and f["marketKey"].endswith("-PERP") for f in r["fills"])
PY
```
