# AVAX Hull and ROC Impulse Acceleration

**slx202 · Native [V2 document](strategy.json) · Binance spot AVAXUSDT · 1h · 2025**

A rising average describes direction. It says little about whether the latest
three hours are adding speed. This graph waits for a shortfall in pace, then
buys a return to faster progress only when hourly volume is unusual. The
test was profitable before fees but negative after fees.

## What counts as acceleration

The Hull average spans 24 hours. Its slope over the last three bars must be
positive, and the 12-hour simple percentage return must be positive. One
quarter of that return is the reference pace for a three-hour interval. This
is a linear comparison of simple rates. It ignores compounding and the two
horizons overlap.

| Phase | Decision |
| --- | --- |
| Scan | In the rising regime, arm while ROC(3) is at or below ROC(12) / 4. |
| Armed | In the next six bars, require a fresh upward crossing of that pace, a close above HMA(24), and a volume z-score ≥ 0.5. Cancel if the regime fails or time runs out. |
| Full | Buy once. Manage a fixed initial ATR risk, then ratchet the stop or send a time exit. |
| Reset | Wait until the realized-loss guard and post-loss cooldown both permit another scan. |

The 24-volume z-score uses the signal bar and its preceding 23 hourly base
volumes, with the population standard deviation. A zero deviation gives zero.
A one-bar `flow.delay` carries each decision forward. Thus an order at 10:00
uses a signal that was final by 09:00. The current hour cannot supply its own
volume surprise. An eligible fill on the sixth armed evaluation takes priority
over expiry.

## How size and protection fit together

Let B be free USDT, P the preceding close and A the preceding Wilder ATR(24).
The graph gets A by subtracting the one-bar ATR change from the latest ATR.
It passes P and P − 2.5A into `risk.sizing`. The same multiplier parameter
sets the protective stop. The sized quantity is connected directly to
`act.order`, which records P as the reference.

```text
raw AVAX    = 0.002 × B / (2.5 × A)
order AVAX  = floor_to_0.01(min(raw AVAX, 0.15 × B / P, 20000 / P))
```

- Place an IOC market buy only when flat. The risk budget is 0.20% of free
  USDT before costs. The 15% balance and 20,000 USDT ceilings both stayed
  above the unrounded risk-based size in this sample.
- The initial stop is 2.5 prior ATRs below the actual fill, rounded to the
  tick. R is the resulting entry-to-stop distance. At or above 1R of closing
  profit, the stop may tighten to the close less two prior ATRs. Once active,
  the trail can only rise. Submit a market exit after 24 bars if still open.
- Block new setups and orders at a realized loss of 400 USDT or more on the
  UTC day. Require four cooldown bars after a loss. The daily guard leaves
  exits active. It does not limit intraday unrealized loss.
- Entry eligibility ends after bar 8,730. This reserves 30 hours for the
  time exit and any residual inventory. Adjust `lastEntryBar` when changing
  the replay horizon.

## What the Engine recorded

[Engine 1.0.1](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8) · [configuration](backtest.json) · [unmodified report](result.json)

| Measure | Result |
| --- | ---: |
| Input events processed | 8,760 |
| Orders | 161 |
| Fills | 141 |
| Closed positions | 68 |
| Open positions / faulted strategies | 0 / 0 |
| Winners / losers / breakeven | 33 / 35 / 0 |
| Initial balance (USDT) | 100,000 |
| Final balance (USDT) | 99,277.88867395 |
| Gross P&L before commissions (USDT) | 154.28189000 |
| Commissions (USDT) | 876.39321605 |
| Net P&L (USDT) | -722.11132605 |
| Return | -0.72211133% |
| Maximum drawdown (USDT) | 2,004.87644600 |
| Maximum drawdown (%) | 1.9820786222617119254768052800 |

The USDT row includes commissions in net P&L. Gross adds them back once. Drawdown
uses the Engine's marked equity at bar closes. Intrabar losses can be deeper.
The first entry was 2025-01-03 10:00 UTC and the last exit was 2025-12-28 13:00 UTC.
The run disables forced end-of-test liquidation. All orders finished filled or canceled.

## Orders that needed more than one bar

The independent replay matched 68 buys. Of 471 armed setups, 257 lost the
regime and 146 expired. Estimated entry notionals ranged from 2,138.84580000
to 13,062.67200000 USDT. The largest actual entry was 11,096.14806000 USDT.
The seven volume-limited fills involved six orders.

- Two IOC buys received 534.86 of 622.38 AVAX and 676.41 of 1,036.72 AVAX.
  Their remainders were canceled. Both filled quantities received stops.
- Three stop exits took two fills each. The December 20 time exit filled
  213.98, 238.26 and 3.75 AVAX across three bars. The last two pieces traded
  one tick below the following bars' opens. The position finally closed after
  26 hours, two hours after the time-exit request.
- The result therefore has 141 fills for 68 round trips. Final exits split
  into 43 stops (−3,506.40443905 USDT net) and 25 time exits (+2,784.29311300
  USDT net).

The worst UTC day by realized fill P&L including fees was −273.20321676 USDT.
The 400 USDT gate did not bind. A diagnostic run with
`strategies[0].payload.parameterOverrides = {"lossLimit":100}` also had
the same 68 entry timestamps. The sample demonstrates no benefit from that guard.

## What can go wrong

- A high-volume rebound after a large sell-off can satisfy all three filters.
  The Hull average can overshoot, and the pace threshold can fall as an old
  return leaves the window.
- The lagged ATR understates a sudden jump. Actual risk includes fees, entry
  drift and gaps. The worst trade lost 219.93518510 USDT. A time exit can
  leave exposure while the simulated venue waits for volume.
- Hourly volume is an execution budget in this simulator. It does not tell us
  the depth available when a real stop fires. A fixed tick and fixed fees can
  understate costs. Even these fees exceeded the gross profit.
- This is one calendar year with fixed rules. It provides no forward estimate
  of returns or evidence that the chosen thresholds are optimal.

## Market and execution

- [Binance spot](https://www.binance.com/en/fee/trading) · AVAXUSDT · spot, long only, cash account, netting. One dedicated account.
- 8,760 × 1h finalized bars. Opens span [2025-01-01 00:00, 2026-01-01 00:00) UTC.
  Each timestamp is the **exclusive** close boundary. The final close at 2026-01-01 00:00 UTC is included.
- Fixed fee assumptions from the instrument snapshot, maker 10 bp and taker 10 bp on each fill,
  in USDT. The run recorded 0 maker and 141 taker fills.
  Live tiers, discounts and settlement currencies can differ. No rebates.
- The simulated venue walks OHLC, nearer extreme first. Ordinary market orders pay one adverse tick
  (0.001 USDT). A resting stop trades at a continuous crossing or the opening price through a gap.
  A passive limit touch alone earns no fill. Available-size fills share
  1% of bar volume. Seven fills hit that budget. Fill seed 101, no parameter overrides.
- Instrument precision and minimums are fixed in the replay script. Changes to
  Binance's trading rules over the sample are outside this model.

## Checks and sensitivity

- Replaying only through 2025-07-01 00:00 UTC preserved all 71 fills and 4,343
  USDT equity observations strictly before that boundary. This checks for dependence on later data.
- Reconstructing cash and signed inventory from the fills and marking at each close matched
  all 8,760 reported USDT equity points to the last reported decimal.
- Forcing the high first gave -722.11132605 USDT net. Forcing the low first gave
  -722.11132605 USDT net. Other intrabar paths remain possible.
- Doubling both venue fee rates gave -1,589.72400074 USDT net across 140 fills.
  This is a separate cost sensitivity run with all strategy settings fixed.

For each check, change just one field group in a separate copy of the config and rerun the backtest.
Use `end = 1751328000000000000` for the shorter window, `venues[0].barExecution` set to `highFirst` or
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
$example = './examples/community/slx202-v2-hma-roc-impulse-acceleration'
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

def binance(hours):
    step = hours * 3600000
    t = start
    while t < end:
        rows = page(endpoint, symbol=symbol, interval=f"{hours}h",
                    startTime=t, endTime=end-1, limit=1000)
        if not isinstance(rows, list) or not rows:
            raise ValueError((t, rows))
        for row in rows:
            if row[0] != t or row[6] != t + step - 1:
                raise ValueError(("Unexpected candle boundary", t, row))
            yield [t, *row[1:6]]
            t += step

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

start, end = 1735689600000, 1767225600000
endpoint = "https://data-api.binance.vision/api/v3/klines"
symbol = "AVAXUSDT"
export("binance-spot-AVAXUSDT-1h-2025.csv", 1, binance(1),
       "858b4904143ca34d38c6522a273f981f4cb220510f2df550641a4acfc0e9f223",
       "80a7962f57f5bc1b9d5cca50f6a40757fe52b4f6123a32c825f3a9df96d04c3c")

(out / "instrument.json").write_text('''{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/AVAXUSDT",
  "rawSymbol": "AVAXUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "AVAX",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 3,
  "sizePrecision": 2,
  "priceIncrement": "0.001",
  "sizeIncrement": "0.01",
  "multiplier": "1",
  "lotSize": "0.01",
  "maxQuantity": "90000.00",
  "minQuantity": "0.01",
  "maxNotional": "9000000.00000000 USDT",
  "minNotional": "5.00000000 USDT",
  "maxPrice": "10000.000",
  "minPrice": "0.001",
  "marginInit": 0,
  "marginMaint": 0,
  "marginSource": "notMargined",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}''', encoding="ascii")
'@ | python - "$dir"

dotnet restore src/Bytex.Cli
dotnet build src/Bytex.Cli --no-restore
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog add-instrument --path ./catalog --file "$dir/instrument.json"
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog import-csv --path ./catalog --kind bars --file "$dir/binance-spot-AVAXUSDT-1h-2025.csv" --timestamp-format unix_ms --instrument bx-market:v2/BINANCE/AVAXUSDT --candle-series bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider

dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json"
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json" --catalog ./catalog

$report = './reports/slx202-v2-hma-roc-impulse-acceleration/result.json'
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
`306aac669bb0542105087c9adee9e482c95a2e207c097efe9332540c037d9d86` after that removal.
The same bytes with LF line endings hash to
`e92ab45423985415a807d129bc65eb71a0a069f62f3d61dd8d71b63a536306c0`. The comparison with the submission
allows for the host line ending. A failed CSV hash can signal a revised exchange archive.
Stop there and compare inputs before interpreting any difference in results.
