# LINK Exhaustion and Range Reclaim

**slx202 · Native [V2 document](strategy.json) · Binance spot LINKUSDT · 4h · 2024–2025**

When LINK closes near the bottom of its 56-hour range in a rising market,
does a rebound through the preceding candle's high signal a durable turn?
This replay gives a negative answer. The strategy lost money even before
fees. Its 36-hour limit makes the cost of failed rebounds visible.

## From exhaustion to reclaim

The document constructs Williams %R using two stock Engine nodes. With
H and L the highest high and lowest low over 14 candles, unsmoothed
Stochastic %K equals 100 × (close − L) / (H − L). Subtracting 100 gives
100 × (close − H) / (H − L), the Williams reading. `ind.stoch` uses
k = 14 and d = 1. `ind.math` subtracts 100 from the k port. For a flat range
the Engine sets %K to 50, so %R is −50. No external indicator is required.

| Phase | Rule |
| --- | --- |
| Scan | Require EMA(120) to be higher than it was 12 bars ago. Arm at %R ≤ −85. |
| Armed | Over the next six closes, require %R > −65 **and** a close above the preceding candle's high. The EMA slope must stay positive. |
| Full | Buy once. Maintain a stop and a target. Force a market exit after nine bars if neither has executed. |
| Reset | Allow the next scan only when the loss cooldown reports clear and the entry window remains open. |

A nonpositive macro slope cancels an armed setup. A reclaim on the sixth
bar takes precedence over timeout. The 120 bars represent 20 days and the
slope spans two days. The range covers 56 hours. The gap between −85 and
−65 requires the oscillator to leave the bottom of the range before entry.
Neither a low reading by itself nor a %K/%D crossover sends an order.

## Orders and risk

- The graph evaluates at candle closes. One-bar `flow.delay` nodes carry
  the setup, macro regime and reclaim forward. For an entry at t, the
  reclaim close is t−1 and the high it must clear is t−2. All three are
  four-hour bar indices. The arm and reclaim have to be different bars.
- Allocate 10% of free USDT subject to a 12,500 USDT cap. `risk.sizing`
  uses the preceding close. Floor to 0.01 LINK. The supplied market order
  can fill above that estimate. Only one long position can be open.
- `priorAtr` equals Wilder ATR(14) minus its one-bar change. This leaves
  the ATR as of the previous close. `risk.exit` places a reduce-only
  stop-market order two such ATRs below the fill and a reduce-only limit
  target 1.5R above it. R uses the actual fill minus the tick-rounded
  stop. Neither level trails. A resting order can execute before the
  time check on the ninth bar. Remaining orders are canceled on exit.
- `risk.cooldown` blocks entries for six evaluation bars after a realized
  loss, including a stop. A profitable close still passes through Reset.
  Close 4,374 is the last eligible entry. The remaining 12 bars cover
  the maximum holding period plus three bars. Update `lastEntryBar` for
  a different replay length.

## What the Engine recorded

[Engine 1.0.3](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) · [configuration](backtest.json) · [unmodified report](result.json)

| Measure | Result |
| --- | ---: |
| Input events processed | 4,386 |
| Orders | 86 |
| Fills | 48 |
| Closed positions | 24 |
| Open positions / faulted strategies | 0 / 0 |
| Winners / losers / breakeven | 7 / 17 / 0 |
| Initial balance (USDT) | 100,000 |
| Final balance (USDT) | 96,374.81128166 |
| Gross P&L before commissions (USDT) | -3,153.47968000 |
| Commissions (USDT) | 471.70903834 |
| Net P&L (USDT) | -3,625.18871834 |
| Return | -3.62518872% |
| Maximum drawdown (USDT) | 4,747.92875175 |
| Maximum drawdown (%) | 4.7036766655317433538031222100 |

The USDT row includes commissions in net P&L. Gross adds them back once. Drawdown
uses the Engine's marked equity at bar closes. Intrabar losses can be deeper.
The first entry was 2024-02-14 08:00 UTC and the last exit was 2025-12-13 16:00 UTC.
The run disables forced end-of-test liquidation. All orders finished filled or canceled.

## How the trades ended

An independent pass over the candles found 66 armed setups. Twenty expired,
22 lost the rising EMA condition and 24 became positions. The entry filled
at market each time. Net results grouped by final exit include both sides'
fees.

| Last fill | Trades | Net USDT |
| --- | ---: | ---: |
| Stop-market | 9 | −5,034.73005530 |
| Limit target | 1 | +1,165.56639042 |
| Nine-bar market exit | 14 | +243.97494654 |

The 86 orders consist of 24 buys, 24 protective stops, 24 targets and
14 time exits. The engine canceled 38 protective orders. Closed P&L was −46.70986315
USDT in 2024 and −3,578.47885519 USDT in 2025. Both slices come from the
same continuous test with fixed settings.

Engine 1.0.3 starts the six-bar cooldown when the losing position closes.
After the first loss on 15 February 2024, the next entry filled on 18 February
at 00:00 UTC. The allocation and cooldown settings are unchanged.

## What can go wrong

- LINK can rebound within a broader sell-off while a slow EMA still rises.
  Nine stop-outs outweighed all other exits combined. Only one target filled.
- The signal bar can be followed by a gap before the order. The one-bar lag
  can also buy after the rebound has peaked. ATR adapts slowly to jumps.
- A limit may sit behind substantial volume. Four-hour OHLC cannot recover
  the actual queue or the path between prints. A stop through a gap can
  cost more than its nominal distance.
- Twenty-four trades are a small sample. The loss cooldown reduces exposure
  to repeats but can miss the next rebound. This replay gives no evidence
  of a durable positive edge.

## Market and execution

- [Binance spot](https://www.binance.com/en/fee/trading) · LINKUSDT · spot, long only, cash account, netting. One dedicated account.
- 4,386 × 4h finalized bars. Opens span [2024-01-01 00:00, 2026-01-01 00:00) UTC.
  Each timestamp is the **exclusive** close boundary. The final close at 2026-01-01 00:00 UTC is included.
- Fixed fee assumptions from the instrument snapshot, maker 10 bp and taker 10 bp on each fill,
  in USDT. The run recorded 1 maker and 47 taker fills.
  Live tiers, discounts and settlement currencies can differ. No rebates.
- The simulated venue walks OHLC, nearer extreme first. Ordinary market orders pay one adverse tick
  (0.001 USDT). A resting stop trades at a continuous crossing or the opening price through a gap.
  A passive limit touch alone earns no fill. Available-size fills share
  1% of bar volume. No fill hit that budget. Fill seed 101, no parameter overrides.
- Instrument precision and minimums are fixed in the replay script. Changes to
  Binance's trading rules over the sample are outside this model.

## Checks and sensitivity

- Replaying only through 2025-01-01 00:00 UTC preserved all 24 fills and 2,195
  USDT equity observations strictly before that boundary. This checks for dependence on later data.
- Reconstructing cash and signed inventory from the fills and marking at each close matched
  all 4,386 reported USDT equity points to the last reported decimal.
- Forcing the high first gave -3,625.18871834 USDT net. Forcing the low first gave
  -3,625.18871834 USDT net. Other intrabar paths remain possible.
- Doubling both venue fee rates gave -4,083.21899386 USDT net across 48 fills.
  This is a separate cost sensitivity run with all strategy settings fixed.

For each check, change just one field group in a separate copy of the config and rerun the backtest.
Use `end = 1735689600000000000` for the shorter window, `venues[0].barExecution` set to `highFirst` or
`lowFirst` for the paths, or double `venues[0].fees.maker` and `venues[0].fees.taker` together for the fee check.

## Reproduce from the repository root

Use the checkout containing this directory on Engine **1.0.3** at
`3019939dab7045b6fc9102ba1a93f1e6407f760e`. The run used .NET SDK 10.0.405,
PowerShell 7.4+ and Python 3.13 (standard library only). Use a fresh working directory.
The block downloads public exchange candles without credentials, keeps OHLC and base volume
as the original strings, checks the UTC grid and hashes **both** CSVs for each feed.
It imports only close stamps. The temporary input directory is `$dir`.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ((Test-Path ./catalog) -or (Test-Path ./reports)) { throw 'Use a fresh checkout with no catalog or reports' }
$dir = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))).FullName
$example = './examples/community/slx202-v2-williams-r-exhaustion-reclaim'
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

start, end = 1704067200000, 1767225600000
endpoint = "https://data-api.binance.vision/api/v3/klines"
symbol = "LINKUSDT"
export("binance-spot-LINKUSDT-4h-2024-2025.csv", 4, binance(4),
       "b272295aa4cc43b78d00e2053ac98ae0421fc1c45fd715608f21f0011ad35335",
       "e57822fe3b52f03bcfcec267c0ea9dc95101da4cf5d0f33bf6ab865b55fa03fb")

(out / "instrument.json").write_text('''{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/LINKUSDT",
  "rawSymbol": "LINKUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "LINK",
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
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog import-csv --path ./catalog --kind bars --file "$dir/binance-spot-LINKUSDT-4h-2024-2025.csv" --timestamp-format unix_ms --instrument bx-market:v2/BINANCE/LINKUSDT --candle-series bx-candle:v2/BINANCE/LINKUSDT/hour/4/last/provider

dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json"
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json" --catalog ./catalog

$report = './reports/slx202-v2-williams-r-exhaustion-reclaim/result.json'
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
`8aa2ab0ebf938cdd0ddd0c20facdf72f1ae993461235fc7e9184c8828aadeb5b` after that removal.
The same bytes with LF line endings hash to
`db28f555d3feaabe03fb8b0cb19573979c6b3ba789cf449eb5a5db40ddabd957`. The comparison with the submission
allows for the host line ending. A failed CSV hash can signal a revised exchange archive.
Stop there and compare inputs before interpreting any difference in results.
