# Perpetual Donchian Volatility Sizing

Binance USD-M · XRPUSDT perpetual · hourly · 2025 UTC · [JSON V2](strategy.json)

How much exposure does a fixed risk budget buy when hourly ranges contract? This two-sided breakout trades only after the entire recent range migrates to one side of a slower channel. It caps the quantity **before** execution. The [saved replay](result.json) shows why the distinction matters. Every estimate respected both ceilings, yet 13 of 63 entries executed above the smaller ceiling.

The [margin account](backtest.json) lost **2,806.60870791 USDT** on 100,000 USDT including fees and funding. No position remained open.

## Signal and risk budget

C denotes the hourly close and A is Wilder ATR(24), including the current bar. The two Donchian channels exclude it. U, L and M are the high, low and midpoint of the **previous 48** hours. The shorter channel covers the previous 12 hours.

- **Long.** The 12-hour low is strictly above M. C crosses above U but finishes no more than 0.75A beyond it. The previous close must have been at or below its own prior upper boundary.
- **Short.** The 12-hour high is strictly below M. C crosses below L but finishes no more than 0.75A below it. The previous close must have been at or above its own prior lower boundary.
- Both sides require a flat position, no working orders, a ready ATR and a clear `risk.cooldown`. A close on either side of the book starts a 12-bar lockout when the graph observes the position closure. A cross while blocked is consumed.

The market bracket uses the signal close as its sizing reference. Its stop S is C ∓ 2.25A and its profit limit is C ± 6A, with signs for long and short respectively. Round both prices to the nearest 0.0001 USDT. For free USDT balance F and multiplier 1, size in XRP is

```text
risk units    = 0.004 × F / abs(C − S)
ceiling units = min(18,000 USDT, 0.18 × F) / C
quantity      = floor(10 × min(risk units, ceiling units)) / 10
```

Both `act.bracket` nodes use `riskPercent`, `maxNotional` and `maxPercentOfBalance`. Recomputing the 63 sizes from the CSV and last free balance before each entry gives **35 risk-limited, 20 limited by 18,000 USDT and 8 by 18% of free cash**. The venue's affordability check never bound. The declared and applied leverage is 2×. Leverage changes the margin requirement, and does not multiply the size calculated here.

**Largest overshoot.** On June 8 at 07:00 UTC order `O-20250608-070000-101-101-77` bought 8,167.7 XRP. The estimate at 2.2038 was 17,999.97726000 USDT. Execution at 2.2132 created 18,076.75364000 USDT of exposure, 76.75364 above the ceiling. The 9.03837682 USDT commission is separate. Maximum locked collateral in `accounts` was 9,038.37682000 USDT.

## Managing the residual

1. The entry activates a reduce-only stop-market and profit limit. Either can execute within a bar. When the signed close-to-average-fill return first reaches 2%, `flow.latch` turns on. Its rising edge moves the stop to the average fill and sends one `act.scaleOut` for 40% of open units, rounded down. A flat reading resets the latch. Breakeven here is a price before costs.
2. Two consecutive true latch readings enable `act.trail` on the next close after the reduction signal. The surviving stop tightens toward C − 2A for longs or C + 2A for shorts, never loosening. The original target stays fixed. On the 72nd consecutive open observation the graph suppresses new trims and trailing, cancels both exits and sends a market close.
3. The bracket children retain their nominal quantity after a separate scale-out. At execution the netting simulator clips a reduce-only order to the remaining position and cancels the excess. Check `filledQuantity` even on canceled orders. Here 27 such rows executed the remaining balance, 18 stops and nine targets. For example order suffix `-6` sold 3,739.5 of its original 6,232.4 XRP.

The document exposes the risk percentage, stop multiple, two ceilings, trim threshold and percentage, trailing multiple and time limit. The replay uses all defaults.

## Results and costs

| Engine measure | Value |
| --- | ---: |
| Hourly bars / funding updates / cash settlements | 8,760 / 1,094 / 137 |
| Ending USDT balance | 97,193.39129209 |
| Realized and total P&L | −2,806.60870791 USDT (−2.806609%) |
| Maximum sampled equity drawdown | 5,727.54419499 USDT (5.579574%) |
| Orders / fills / canceled orders | 217 / 153 / 91 |
| Closed longs / shorts | 32 / 31 |
| Winners / losers | 30 / 33 |
| Final exit by stop / limit / time | 51 / 11 / 1 |
| Open positions / liquidations / strategy faults / rejects | 0 / 0 / 0 / 0 |

- Executed sales less purchases were **−1,805.90573000 USDT**. At 2 bp maker and 5 bp taker, 11 passive fills cost 23.98449375 and 142 aggressive fills cost 912.01540063. Total fees of 935.99989438 leave **−2,741.90562438** in `positions.realizedPnl`.
- Summing `funding.amount` adds 31.18857880 received and subtracts 95.89166233 paid, a net **−64.70308353 USDT**. That reconciles the positions with account P&L. The venue values each settlement using its latest observed price and signed position. Actual publication milliseconds are preserved, including 478 rates slightly off the hour.
- Market slippage, computed as `filledQuantity × slippage`, was 1,843.03899 USDT on entries, 1,612.05800 on trims and 161.58546 on the time exit. It is already in the execution prices. A market order at a bar close fills halfway toward the high for a buy or low for a sale, rounded to tick. Random slippage is zero.
- The 27 positions that reached a trim earned 9,198.54081641 USDT after fees before funding. The other 36 lost 11,940.44644079. Reaching the trim requires a favorable move, so this split cannot establish that trimming added value.

## What can go wrong

A quiet approach to the channel edge can be followed by a gap. ATR is backward-looking and the stop distance starts at the signal price. Twenty-three individual positions lost more than 400 USDT before funding. The lockout can miss a reversal. The trail waits for a second close with the latch on.

The simulator uses netting, rate-based margin, liquidation enabled, zero latency, seed 2025, full probability on a limit touch and the default 10% bar-volume share. Its path is open → nearer extreme → farther extreme → close. Both `lowFirst` and `highFirst` produced the same ending balance here. These are OHLC paths with no queue, order-book impact, exchange risk tiers or independent mark-price feed. Real venues can handle oversized reduce-only exits differently. One in-sample year cannot validate the risk budget.

## Reproduce the run

Use the checkout containing this directory on BYTEX Engine **1.0.1** ([1aa9c579c9d94f5d4a79498b785a7e7b9a20720d](https://github.com/BYTEX-TRADE/bytex/commit/1aa9c579c9d94f5d4a79498b785a7e7b9a20720d)). Run the Bash blocks in order from the repository root with the .NET 10 SDK and Python 3. Use a fresh checkout or an empty `./catalog` and fresh output directories. All relative paths are rooted here.

### Market data

The [Binance USD-M market data API](https://developers.binance.com/en/docs/catalog/core-trading-derivatives-trading-usd-s-m-futures/api/rest-api/market-data) supplies the futures candles. The script checks the open and inclusive close of each UTC hour in 2025. It timestamps the completed bar at **open + 3,600,000 ms** and preserves the five OHLCV strings. SHA-256 covers the entire ASCII CSV including its header, CRLFs and final newline. Each input has 8,760 bars, from 2025-01-01 01:00 through 2026-01-01 00:00 UTC inclusive. The configuration uses Unix nanoseconds for these same boundaries.

The second download uses Binance's historical funding endpoint within the **close-stamped replay bounds**. It keeps the original millisecond timestamps and signed fractional rates. No synthetic eight-hour grid or forward fill is used.

For an independent check I compared the REST candles with [Binance’s monthly archive](https://data.binance.vision/?prefix=data/futures/um/monthly/klines/XRPUSDT/1h/). All OHLC values matched. Volume differed only for the January 14 bars **opening** at 13:00 and 15:00 UTC. Substituting the archive volumes produced identical report bytes after removing the three timing fields. The checksum below pins the REST version.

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
endpoint = "https://fapi.binance.com/fapi/v1/klines"
expected = {
    "XRPUSDT": "721dbfaf77eb4f0aeda76b446e9f649c3c8c44141d687a741a91473c36357976",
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

python3 - <<'PY'
import csv, hashlib, json
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import urlopen

start, end = 1735693200000, 1767225600000
cursor = start
rates = []
while cursor <= end:
    query = urlencode(dict(symbol="XRPUSDT", startTime=cursor, endTime=end, limit=1000))
    with urlopen("https://fapi.binance.com/fapi/v1/fundingRate?" + query, timeout=60) as response:
        page = json.load(response)
    for row in page:
        t = row["fundingTime"]
        if row["symbol"] != "XRPUSDT" or not cursor <= t <= end:
            raise ValueError("Unexpected settlement")
        rates.append([t, row["fundingRate"]])
        cursor = t + 1
    if len(page) < 1000:
        break
path = Path("XRPUSDT-funding.csv")
with path.open("w", encoding="ascii", newline="") as f:
    writer = csv.writer(f, lineterminator="\r\n")
    writer.writerow(["timestamp", "rate"])
    writer.writerows(rates)
digest = hashlib.sha256(path.read_bytes()).hexdigest()
print(path, len(rates), digest)
if len(rates) != 1094 or digest != "dbe5fbe0e6b5ffbb8936b6ab41137c9c623a2a7b6b666469ad61dae34f8b6bbf":
    raise ValueError("Funding history mismatch")
PY
```

### Instrument and replay

This simulated linear contract uses a 0.0001 USDT tick, 0.1 XRP lot and 5 USDT minimum. It fixes reference initial and maintenance rates at 5% and 2.5% and pins metadata time to the start of 2025. The leverage and flat margin model are separate from the notional ceilings.

The CLI imports the bars. Its CSV command does not support funding, so the embedded .NET 10 file-based helper writes the second stream with `MarketArchive.WriteFundingRatesAsync` and checks the round trip. `XrpFunding.cs` is a temporary data loader in the repository root. The strategy itself uses only Engine nodes.

```bash
cat > XRPUSDT.json <<'JSON'
{
  "kind": "CryptoPerpetual",
  "id": "bx-market:v2/BINANCE/XRPUSDT-PERP",
  "rawSymbol": "XRPUSDT",
  "assetClass": "crypto",
  "instrumentClass": "swap",
  "baseCurrency": "XRP",
  "quoteCurrency": "USDT",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 4,
  "sizePrecision": 1,
  "priceIncrement": "0.0001",
  "sizeIncrement": "0.1",
  "multiplier": "1",
  "lotSize": "0.1",
  "minQuantity": "0.1",
  "minNotional": "5.00000000 USDT",
  "marginInit": 0.05,
  "marginMaint": 0.025,
  "marginSource": "venueWideDefault",
  "makerFee": 0.0002,
  "takerFee": 0.0005,
  "eventTime": 1735689600000000000,
  "createdTime": 1735689600000000000
}
JSON

example=examples/community/slx202-v2-perp-donchian-vol-sizing
dotnet restore src/Bytex.Cli
bytex() { dotnet run --project src/Bytex.Cli --no-restore -- "$@"; }

bytex catalog add-instrument --path ./catalog --file XRPUSDT.json
bytex catalog import-csv --path ./catalog --kind bars --file XRPUSDT-2025-1h.csv \
  --instrument bx-market:v2/BINANCE/XRPUSDT-PERP --timestamp-format unix_ms \
  --candle-series bx-candle:v2/BINANCE/XRPUSDT-PERP/hour/1/last/provider
cat > XrpFunding.cs <<'CS'
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
#:project ./src/Bytex.Data/Bytex.Data.csproj
using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

MarketKey key = MarketKey.Parse("bx-market:v2/BINANCE/XRPUSDT-PERP");
var archive = new MarketArchive(args[0]);
var rates = File.ReadLines(args[1]).Skip(1).Select(line =>
{
    string[] row = line.Split(',');
    var time = new UnixNanos(checked(long.Parse(row[0], CultureInfo.InvariantCulture) * 1_000_000L));
    decimal rate = decimal.Parse(row[1], CultureInfo.InvariantCulture);
    return new FundingRateUpdate(key, rate, null, time, time);
}).ToArray();
if (rates.Length != 1094 || (await archive.FundingRatesAsync(key)).Count != 0)
{
    throw new InvalidOperationException("Check input length and use an empty funding stream.");
}
await archive.WriteFundingRatesAsync(rates);
if (!rates.SequenceEqual(await archive.FundingRatesAsync(key)))
{
    throw new InvalidOperationException("Funding round trip failed.");
}
Console.WriteLine($"Verified {rates.Length} funding updates.");
CS
dotnet run --file ./XrpFunding.cs -- ./catalog XRPUSDT-funding.csv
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

run = "slx202-v2-perp-donchian-vol-sizing"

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
    if hashlib.sha256(lf).hexdigest() != "03d34149a1b8ae316969666507f6d081a9ed9a266766fdf4beb1642e1c805003":
        raise ValueError("Unexpected report contents")
PY
```
