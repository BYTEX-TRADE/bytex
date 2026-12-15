# ETH/BTC perpetual pairs spread

ETH and BTC often move together. This strategy looks for a large move in their
price ratio while their returns are still correlated. It buys the cheaper leg
and sells roughly the same USDT value of the richer leg. The trade earns money
if the ratio comes back far enough to cover four taker fees, slippage and net
funding. A sustained change in the ratio can hurt both the signal and the hedge.

## Trading rules

- Pair Bybit linear `ETHUSDT-PERP` and `BTCUSDT-PERP` **four-hour last-price
  bars** by close time. Ignore revisions, duplicates and stale closes. After
  a gap, flatten at the next matched close and warm up again.
- Set the spread to `ln(ETH close) − ln(BTC close)`. Score it against the mean
  and population standard deviation of the **previous 84** matched spreads
  (14 days). The first possible decision is close 85. Measure Pearson correlation
  over the 84 four-hour log returns ending at the current close. Zero variance
  prevents entry.
- Enter once per excursion when `2 ≤ |z| < 3.5` and correlation is at least
  `0.70`. A positive z-score sells ETH and buys BTC. A negative one buys ETH
  and sells BTC. Another entry requires a return inside `|z| < 2`.
- Target 25,000 USDT per leg from 100,000 USDT of starting capital. Round BTC
  down to 0.001 BTC, then match its actual notional by rounding ETH down to
  0.01 ETH. Skip the pair if either size fails the contract limits. Gross
  exposure starts near 50% of initial capital. Lot rounding and subsequent
  price moves leave some net exposure. There is no rebalancing or pyramiding.
- Send two fill-or-kill market orders in the same callback. Each instrument
  has its own route, so fills are **not atomic**. If an entry fails, unwind
  the other leg, including a late fill.
- Close both legs with reduce-only market orders on a matched close at
  `|z| ≤ 0.5` (reversion), `|z| ≥ 3.5` (divergence), or after 42 bars (7 days).
  An unmatched position also triggers an exit. Stops are checked every four
  hours and cannot cap intrabar losses. `flattenAt` reserves the final interval
  for settlement. `OnStop` cancels orders, closes positions and unsubscribes.

## Reproduce the run

Use the repository root and a single Bash session. The engine revision is
`a0e400c3438e29dd0839bca6b081491c097606b2`. The verified build used .NET SDK
10.0.116 on Linux. Build the CLI and plugin in Release mode.

```bash
example=examples/community/astrorehan-eth-btc-pairs-spread
flock -o ~/.bytex-build.lock dotnet build src/Bytex.Cli --configuration Release --disable-build-servers
flock -o ~/.bytex-build.lock dotnet build "$example/AstrorehanEthBtcPairsSpread.csproj" --configuration Release --disable-build-servers
export PATH="$PWD/src/Bytex.Cli/bin/Release/net10.0:$PATH"
```

### Fetch the public Bybit history

This CLI revision has `catalog fetch-instruments` but no `catalog fetch` for
bars or funding. [Fetch.cs](Fetch.cs) is a separate .NET file-based app. It
uses the repository's `BybitHistory` adapter and `MarketArchive` writer. It
reads Bybit's public `/v5/market/kline` and `/v5/market/funding/history` for
`category=linear`, symbols `ETHUSDT` and `BTCUSDT`. No credentials are needed.
Start with an absent catalog directory. The app refuses to append to an
existing archive and checks every expected timestamp.

```bash
flock -o ~/.bytex-build.lock dotnet run --file "$example/Fetch.cs" --configuration Release --disable-build-servers -- "$example/catalog"
bytex catalog check --path "$example/catalog"
bytex catalog info --path "$example/catalog"
(cd "$example/catalog" && find . -type f | LC_ALL=C sort | xargs sha256sum)
```

The UTC window runs from 2025-01-01 00:00 through 2026-01-01 00:00. The
opening boundary is excluded for close and funding timestamps. Each leg
has 2,190 closes starting at 04:00 and 1,095 funding rates starting at 08:00
on January 1, 2025. Both streams include the final midnight. The helper pins
the linear contract filters and first margin tier observed on 2026-12-15
from Bybit's `/v5/market/instruments-info` and `/v5/market/risk-limit`.
These are fixed simulation assumptions throughout 2025.

### Run and check

```bash
bytex --plugins "$example/bin/Release/net10.0" backtest --config "$example/backtest.json" --output ./reports
```

[backtest.json](backtest.json) uses a USDT margin account with netting and
1× leverage. All fills pay the adapter's 0.055% taker rate (maker 0.020%).
The simulator uses the last close, one adverse tick per fill (0.01 USDT for
ETH, 0.10 for BTC), seed 42 and a 1% bar volume cap. The cap never bound a
fill. Both close prices are dispatched before funding at a shared timestamp.
With 100 ms order latency, funding applies to the position held at settlement,
before orders from that close fill. This approximates the funding mark with
the last trade price. Bars cannot reproduce the order book or price changes
during that latency.

The submitted [result.json](result.json) is the unedited first of two verified
reports. Both runs agreed on every field except the three wall-clock fields.
This check compares a fresh run, verifies the paired fills and reconciles the
account with funding using Python 3.

```bash
python3 - "$example/result.json" ./reports/eth-btc-pairs-spread/result.json <<'PY'
import json, sys
from decimal import Decimal

def read(path):
    with open(path) as stream:
        result = json.load(stream, parse_float=Decimal)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        del result[key]
    return result

expected, actual = map(read, sys.argv[1:])
assert actual == expected
assert "funding" in actual["applied"] and not actual["faultedStrategies"]
assert actual["trades"]["openPositions"] == 0
fills = actual["fills"]
for i in range(0, len(fills), 2):
    a, b = fills[i:i+2]
    assert a["eventTime"] == b["eventTime"]
    assert a["marketKey"] != b["marketKey"] and a["side"] != b["side"]
c = actual["currencies"][0]
funding = sum(row["amount"] for row in actual["funding"])
assert c["startingBalance"] + c["totalPnl"] + funding == c["endingBalance"]
print(len(fills), "fills,", funding, "USDT net funding,", c["endingBalance"], "USDT final")
PY
```

## Verified 2025 results

| Measure | Result |
| --- | ---: |
| Matched closes / total events fed to the engine | 2,190 / 6,570 |
| Orders / fills | 120 / 120 |
| Closed leg positions / completed pairs / open positions | 60 / 30 / 0 |
| Reversion / divergence / time exits, in pairs | 16 / 8 / 6 |
| Funding payments | 586 (293 per leg) |
| Net funding, ETH / BTC | −64.92506828 / +76.79754568 USDT |
| Trading commissions | 1,654.57957194 USDT |
| Position P&L after commissions | +1,799.41602806 USDT |
| Engine `returnPercent` | +1.7994160280600% |
| Last position equity curve point | 101,799.41602806 USDT |
| Maximum drawdown | 5,845.70795590 USDT (5.5893271323603801362022883800%) |
| Sharpe ratio (daily returns, annualized with √252) | 0.2588927599151512 |
| Final account equity, flat and including funding | **101,811.28850546 USDT** |
| Account return including funding | **+1.81128850546%** |

The engine reports funding separately from position P&L. Its return, drawdown
and Sharpe use the position results or curve. The balance adds **11.87247740
USDT** in net funding. The `applied` list contains `funding`. All 30 pairs
opened and closed with matching leg timestamps, with no liquidations.
Commissions consumed almost half the trading gain before fees. The drawdown
exceeded the year's gain, and a single year gives limited evidence that the
spread will keep reverting.

## Catalog SHA-256

Two independent downloads produced identical Parquet and instrument hashes.
The archive assigns fresh IDs to segments and commit manifests. Match each
Parquet file by stream and hash. Manifest contents include the new segment
ID, so their hashes below identify only the verified catalog. Paths are
relative to the catalog root.

```text
c86a655f39efc793224af113315c5a537e9b1e7437ec934b4bd8907463af8a9c  ./bars/bx-candle%3Av2%2FBYBIT%2FBTCUSDT-PERP%2Fhour%2F4%2Flast%2Fprovider/commits/8779cb40159a4c33b33fc30eb394cffb.json
2b5b6f38311954532308495f0b8ee8619d0011a3aa098cb77afacf16eaa5b603  ./bars/bx-candle%3Av2%2FBYBIT%2FBTCUSDT-PERP%2Fhour%2F4%2Flast%2Fprovider/segments/3287ff120b92410280e07d7dbcbf9573.parquet
2b6eaded60218fb09fa4f1217652334d5d935fbf5767a230d30c686ada2ad107  ./bars/bx-candle%3Av2%2FBYBIT%2FETHUSDT-PERP%2Fhour%2F4%2Flast%2Fprovider/commits/e1cff3f194004ac69ed90a22c4e51db6.json
2381754ec9c9512fdb5718fda30626a000cb47cf57741c7a9ac91bc47176dc95  ./bars/bx-candle%3Av2%2FBYBIT%2FETHUSDT-PERP%2Fhour%2F4%2Flast%2Fprovider/segments/cec1b3905b294733920ac7c909bd9843.parquet
99aa65455ce01e7764a2307ac1cf60188edd50f1c20c61ed3476f855143f89f5  ./funding/bx-market%3Av2%2FBYBIT%2FBTCUSDT-PERP/commits/516ec30ae1b34469baa4d48000c628c2.json
397ff17179b22beb4a1069e98c4f3f0ce24e512ce0f67f08e22248dcebeb640e  ./funding/bx-market%3Av2%2FBYBIT%2FBTCUSDT-PERP/segments/c9ff9cd747ef4d48813bed62eb352c8f.parquet
c7c26738d13be235f723ffab693424efbd992aa1bee7d757b8f9c2adf997bb3c  ./funding/bx-market%3Av2%2FBYBIT%2FETHUSDT-PERP/commits/dc08eff3c59c4e269cb5a38fc6118b4b.json
d08e0ef4c21c7c1a1191922fcdfe34e28febe32716c975cf5d61d4791a10c788  ./funding/bx-market%3Av2%2FBYBIT%2FETHUSDT-PERP/segments/c2e5742f361c4d2e92513e0e143826cd.parquet
395c818b90a853c6fbbb4bffe64a332e7540738ed6b3edd85f1b5a70780efc38  ./instruments/bx-market%3Av2%2FBYBIT%2FBTCUSDT-PERP.json
4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5  ./instruments/bx-market%3Av2%2FBYBIT%2FETHUSDT-PERP.json
```
