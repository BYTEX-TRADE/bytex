# OKX ETH Ribbon Pullback and Breakeven Trail

**slx202 · Native [V2 document](strategy.json) · OKX spot ETH-USDT · 4h · 2024–2025**

The trade starts with an ordered EMA ribbon and a test of its middle line.
A later close has to beat both the fast average and the preceding high.
The position changes character only after a partial sale executes. The
remaining ETH then gets a cost-adjusted floor and a tighter trailing stop.

## Five phases

| Phase | What the graph does |
| --- | --- |
| Scan | Require EMA(8) > EMA(21) > EMA(55). Arm when the low reaches or crosses the middle EMA and the close is above the slow EMA but no higher than the fast EMA. |
| Armed | Within six more bars require a close above both EMA(8) and the preceding high, with the ribbon still ordered. Cancel if order is lost or time expires. |
| Full | Keep the initial stop two ATRs below entry. A close at or above 1.5R schedules a sale of half the position at the next close. |
| Runner | After the partial fill, protect the residual with an entry-based floor. On subsequent closes ratchet it up to the close less 1.5 prior ATRs when that improves protection. |
| Reset | Wait for the post-loss cooldown to clear before returning to Scan. |

All market signals are computed on finished candles. Each setup, ribbon
check and resumption travels through a one-bar `flow.delay`. For an entry at
bar t the resumption is at t−1 and its comparison high at t−2. The pullback
must precede that resumption. An eligible fill on the sixth armed bar takes
precedence over expiry.

## Sizing and order ownership

- Size with 12% of free USDT at the previous close, subject to a 15,000 USDT
  estimated notional ceiling. Floor quantity to 0.000001 ETH. A market fill
  can differ from the sizing price. No leverage, short sales or pyramiding.
- Subtract the one-bar change in Wilder ATR(14) from its current value to
  obtain the preceding ATR. `risk.exit` places a reduce-only stop two such
  ATRs below actual entry. R is the distance to the tick-rounded stop.
  The stop can execute inside the next bar.
- A high alone cannot trigger a sale. A 1.5R close in Full passes through
  a one-bar `flow.delay`. At the next 4h close, price may have retreated.
  The graph checks that it is still in Full, the position is still managed,
  its size is unchanged and fewer than 30 bars have elapsed since entry.
  Even a partial stop fill blocks the sale. The delay runs in every phase
  so a signal cannot carry over to a later trade.
- A reduce-only market `act.order` sells half the ETH, rounded down.
  Immediate-or-cancel keeps any unfilled amount from trading on a later bar.
  Only an actual fill resizes the protective order and drives
  `act.moveStop` to 1.0022 × the entry fill, rounded to the tick.
  This 22 bp buffer allows for two 10 bp taker fees and a small cushion.
  The same fill moves the document into Runner. Only then can `act.trail`
  tighten that stop. Neither action may lower it.
- If still open after 30 bars, close the balance at market. This five-day
  clock starts with the initial fill and survives the reduction. The time
  stop and the sale check share `holdBars` so expiry takes priority.
  After a loss, `risk.cooldown` blocks six bars. After a winner the graph
  still goes through Reset.
- Bar 4,350 is the entry cutoff. That leaves six days for the position to
  close. Update `lastEntryBar` when using a different replay length.

## What the Engine recorded

[Engine 1.0.1](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8) · [configuration](backtest.json) · [unmodified report](result.json)

| Measure | Result |
| --- | ---: |
| Input events processed | 4,386 |
| Orders | 88 |
| Fills | 78 |
| Closed positions | 35 |
| Open positions / faulted strategies | 0 / 0 |
| Winners / losers / breakeven | 14 / 21 / 0 |
| Initial balance (USDT) | 100,000 |
| Final balance (USDT) | 99,808.75852725 |
| Gross P&L before commissions (USDT) | 661.53671851 |
| Commissions (USDT) | 852.77819126 |
| Net P&L (USDT) | -191.24147275 |
| Return | -0.1912414727500% |
| Maximum drawdown (USDT) | 4,739.23121715 |
| Maximum drawdown (%) | 4.5720466030660303439016262500 |

The USDT row includes commissions in net P&L. Gross adds them back once. Drawdown
uses the Engine's marked equity at bar closes. Intrabar losses can be deeper.
The first entry was 2024-01-14 00:00 UTC and the last exit was 2025-12-12 16:00 UTC.
The run disables forced end-of-test liquidation. All orders finished filled or canceled.

## Checking the handoff

An independent replay identified 57 setups. Six expired, 16 lost alignment
and 35 bought ETH. Eight reached the partial sale. The full trade P&L of
those eight was +8,427.78683641 USDT. The other 27 lost 8,619.02830916 USDT
together. This grouping uses realized outcomes and cannot be used to decide
which entries to take.

All eight reductions filled one bar after confirmation. To inspect the
first, rerun copies of the config ending at these two closes on 2024-02-14.
Both diagnostics intentionally stop mid-trade.

| UTC | Config `end` | Observation |
| --- | --- | --- |
| 12:00 | `1707912000000000000` | The 2,755.97 close cleared 1.5R at 2,707.375. All 4.662463 ETH remained protected at 2,546.55. |
| 16:00 | `1707926400000000000` | Fill `T-4` sold 2.331231 ETH at 2,749.52. The stop on 2.331232 ETH rose to 2,616.62, based on the 2,610.88 entry. |

In the full replay that stop eventually reached 2,774.48. Repeating the
two checks for each reduction confirmed that the initial stop stayed in
place until the sale filled. One of the eight sales filled after the close
had fallen back below 1.5R.

The complete run has 35 buys, 35 protective orders, eight partial sales and
ten time exits. Twenty-five protective orders filled and ten were canceled.
Closed-position P&L was +1,347.23224609 USDT in 2024 and −1,538.47371884
USDT in 2025. The two calendar slices use the same settings.

## What can go wrong

- The three EMAs share one price series and lag a reversal together. A low
  through the middle line can be the start of a larger decline. Waiting
  for confirmation adds another four hours.
- If the next close is already below the cost floor, moving the stop after
  the sale can immediately exit the remainder at a loss. Rounding, spread,
  partial fills and delayed stop amendments can also consume the buffer.
- The 1.5R rule reduces participation in a long trend. Most positions never
  reached it. Even a positive gross result did not cover commissions.
- There are only 35 trades from one venue. The fixed thresholds were not
  optimized over this sample. Bar data cannot reconstruct queue depth,
  order latency or the path taken between the extremes.

## Market and execution

- [OKX spot](https://www.okx.com/fees) · ETH-USDT · spot, long only, cash account, netting. One dedicated account.
- 4,386 × 4h finalized bars. Opens span [2024-01-01 00:00, 2026-01-01 00:00) UTC.
  Each timestamp is the **exclusive** close boundary. The final close at 2026-01-01 00:00 UTC is included.
- Fixed fee assumptions from the instrument snapshot, maker 8 bp and taker 10 bp on each fill,
  in USDT. The run recorded 0 maker and 78 taker fills.
  Live tiers, discounts and settlement currencies can differ. No rebates.
- The simulated venue walks OHLC, nearer extreme first. Ordinary market orders pay one adverse tick
  (0.01 USDT). A resting stop trades at a continuous crossing or the opening price through a gap.
  A passive limit touch alone earns no fill. Available-size fills share
  1% of bar volume. No fill hit that budget. Fill seed 101, no parameter overrides.
- Instrument precision and minimums are fixed in the replay script. Changes to
  OKX's trading rules over the sample are outside this model.

## Checks and sensitivity

- Replaying only through 2025-01-01 00:00 UTC preserved all 44 fills and 2,195
  USDT equity observations strictly before that boundary. This checks for dependence on later data.
- Reconstructing cash and signed inventory from the fills and marking at each close matched
  all 4,386 reported USDT equity points to the last reported decimal.
- The high-first and low-first runs each gave -191.24147275 USDT net.
  Other intrabar paths remain possible.
- Doubling both venue fee rates gave -1,029.22516924 USDT net across 78 fills.
  This is a separate cost sensitivity run with all strategy settings fixed.

For each check, change just one field group in a separate copy of the config and rerun the backtest.
Use `end = 1735689600000000000` for the shorter window, `venues[0].barExecution` set to `highFirst` or
`lowFirst` for the paths, or double `venues[0].fees.maker` and `venues[0].fees.taker` together for the fee check.

## Reproduce from the repository root

Use the checkout containing this directory on Engine **1.0.1** at
`0cc833dadc17d5e616a2109f1c7f184541184ab8`. The run used .NET SDK 10.0.405,
PowerShell 7.4+ and Python 3.13 (standard library only). Use a fresh working directory.
The block downloads public exchange candles without credentials, keeps OHLC and base volume
as the original strings, checks the UTC grid and hashes **both** CSVs for each feed.
It imports only close stamps. The temporary input directory is `$dir`.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ((Test-Path ./catalog) -or (Test-Path ./reports)) { throw 'Use a fresh checkout with no catalog or reports' }
$dir = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))).FullName
$example = './examples/community/slx202-v2-okx-eth-ema-ribbon-pullback'
@'
import csv, hashlib, io, json, sys, time
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen

out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)

def page(url, **params):
    req = Request(url + "?" + urlencode(params), headers={"User-Agent": "bytex-replay/1.0"})
    for attempt in range(5):
        try:
            with urlopen(req, timeout=45) as r:
                return json.load(r)
        except (OSError, ValueError):
            if attempt == 4:
                raise
            time.sleep(2 ** attempt)

def okx(hours):
    before = end
    while before > start:
        response = page(endpoint, instId=symbol, bar=f"{hours}H", after=before, limit=300)
        if response["code"] != "0" or not response["data"]:
            raise ValueError(response)
        for row in response["data"]:
            t = int(row[0])
            if t >= before or row[8] != "1":
                raise ValueError(("Overlapping page or incomplete candle", row))
            if t >= start:
                yield [t, *row[1:6]]
        before = min(int(row[0]) for row in response["data"])
        time.sleep(0.25)

def export(name, hours, bars, open_hash, close_hash):
    step = hours * 3600000
    rows = sorted(bars)
    if [r[0] for r in rows] != list(range(start, end, step)):
        raise ValueError("Missing, duplicate or unexpected bars in " + name)
    for shift, prefix, expected in [(0, "open-", open_hash), (step, "", close_hash)]:
        buffer = io.StringIO(newline="")
        w = csv.writer(buffer, lineterminator="\r\n")
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows([t + shift, *values] for t, *values in rows)
        b = buffer.getvalue().encode("ascii")
        digest = hashlib.sha256(b).hexdigest()
        print(prefix + name, len(rows), digest)
        if digest != expected:
            raise ValueError("Exchange data or formatting changed. Stop before import.")
        (out / (prefix + name)).write_bytes(b)

start, end = 1704067200000, 1767225600000
endpoint = "https://www.okx.com/api/v5/market/history-candles"
symbol = "ETH-USDT"
export("okx-spot-ETH-USDT-4h-2024-2025.csv", 4, okx(4),
       "1af4a705a7d3fb24949bedfe30a6ecb32e33b89c0dfacc06d01888622b6fc8ff",
       "7f9e6a8ea39ccbab06e5b0a9352d0c0fdc510ca0ede3c0e2443ad81f41c77900")

(out / "instrument.json").write_text('''{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/OKX/ETH-USDT",
  "rawSymbol": "ETH-USDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "ETH",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 6,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.000001",
  "multiplier": "1",
  "lotSize": "0.000001",
  "maxQuantity": "999999999999.000000",
  "minQuantity": "0.000100",
  "maxNotional": "20000000.00000000 USDT",
  "marginInit": 0,
  "marginMaint": 0,
  "marginSource": "notMargined",
  "makerFee": 0.0008,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}''', encoding="ascii")
'@ | python - "$dir"

dotnet restore src/Bytex.Cli
dotnet build src/Bytex.Cli --no-restore
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog add-instrument --path ./catalog --file "$dir/instrument.json"
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog import-csv --path ./catalog --kind bars --file "$dir/okx-spot-ETH-USDT-4h-2024-2025.csv" --timestamp-format unix_ms --instrument bx-market:v2/OKX/ETH-USDT --candle-series bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider

dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json"
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json" --catalog ./catalog

$report = './reports/slx202-v2-okx-eth-ema-ribbon-pullback/result.json'
dotnet run --project src/Bytex.Cli --no-restore -- backtest --config "$example/backtest.json" --output ./reports
Copy-Item -LiteralPath $report -Destination "$dir/first.json"
dotnet run --project src/Bytex.Cli --no-restore -- backtest --config "$example/backtest.json" --output ./reports
@'
import hashlib, json, re, sys
from decimal import Decimal
from pathlib import Path

def stable(file):
    data, n = re.subn(rb'(?m)^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]*\r?\n',
                      b"", Path(file).read_bytes())
    if n != 3:
        raise ValueError("Expected three timing fields")
    return data

first, second, submitted = map(stable, sys.argv[1:])
if first != second:
    raise ValueError("Repeats differ beyond the three timing fields")
# The CLI uses the platform line ending. Compare the two local runs before any conversion.
if first.replace(b"\r\n", b"\n") != submitted.replace(b"\r\n", b"\n"):
    raise ValueError("Replay differs from the checked-in report")
print("Repeat SHA-256", hashlib.sha256(first).hexdigest())
r = json.loads(first, parse_float=Decimal)
if r["faultedStrategies"] or r["trades"]["openPositions"] or len(r["fills"]) < 25:
    raise ValueError("Unexpected run state")
usd = next(x for x in r["currencies"] if x["currency"] == "USDT")
print(r["totalOrders"], "orders,", len(r["fills"]), "fills,", r["trades"]["closedPositions"], "closed")
for key in ("endingBalance", "totalPnl", "totalCommissions", "maxDrawdown", "maxDrawdownPercent"):
    print(key, usd[key])
'@ | python - "$dir/first.json" "$report" "$example/result.json"
```

The two local reports must match byte for byte after removing only `runStarted`,
`runFinished` and `elapsedSeconds`. The Windows replay produced SHA-256
`c519e51e3ed01d38c9132e3ec7bdef70cb017dd96d70c8f7fd8f61df6d22ac8f` after that removal.
The same bytes with LF line endings hash to
`b80df472a6c9a897679de0a037f473a0c88624940b123d888d2cf6d8778ee63f`. The comparison with the submission
allows for the host line ending. A failed CSV hash can signal a revised exchange archive.
Stop there and compare inputs before interpreting any difference in results.
