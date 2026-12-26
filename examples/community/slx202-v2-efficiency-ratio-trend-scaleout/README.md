# BTC Path Efficiency Trend Scale-Out

**slx202 · Native [V2 document](strategy.json) · Binance spot BTCUSDT · 4h · 2024–2025**

A one-day burst can come from a single candle. This strategy asks whether the
longer path was already efficient before a short pause and whether the next
burst has buying volume behind it. It trades only the renewed lead of the
short horizon. The run gained 297.39750825 USDT after commissions. Doubling
the modeled fees turned that gain into a loss.

## The signal

For n close-to-close changes, divide the net price move by the sum of absolute
changes and multiply by 100. This is the signed efficiency ratio in percent.
The built-in Chande momentum oscillator (`ind.cmo`) calculates it directly.
A flat path scores zero. The sign matters because the cash account only buys.

| Phase | Decision |
| --- | --- |
| Scan | Require 36-bar efficiency ≥ 15 for two consecutive closes. Arm when 6-bar efficiency falls to or below the 36-bar reading. |
| Armed | Within six more bars, the 6-bar reading must cross above the 36-bar reading while the latter is still ≥ 15. Require positive three-bar OBV slope. Expire on lost efficiency or timeout. |
| Full | A close at or above 1R schedules a sale of 33% at the next close. |
| Reduced | A close at or above 2R in this phase schedules a sale of half the remainder at the next close. |
| Runner | Leave the residual to the protective stop or time limit. |
| Cool | After any exit, wait two full bars before scanning again. |

The two windows represent one day and six days. The three-bar volume check
asks whether net signed base volume was positive over the latest half day.
The rule uses a crossover, so a sustained lead cannot keep generating entries.
A qualifying fill wins over an expiry on the sixth armed bar.

## Clock and risk

- The graph evaluates on bar closes. Three one-bar `flow.delay` nodes carry
  setup, trend validity and confirmation forward. A cross at 12:00 UTC can buy
  at 16:00 at the earliest. `level.prevBar` supplies the sizing close.
- `priorAtr` subtracts the one-bar change from Wilder ATR(14), recovering ATR
  through the previous close. Entry size targets 15,000 USDT, capped at 20%
  of free USDT at that reference. Quantity rounds down to 0.00001 BTC.
  Price changes can overshoot the estimate. The largest entry cost 15,392.50312740 USDT before fees.
- One position at a time. A reduce-only stop starts two prior ATRs below the
  actual fill. R stays fixed at the tick-rounded initial risk per BTC.
- Each stage has its own one-bar `flow.delay`. Only the matching phase can
  confirm or execute a reduction. The delays run every bar so unused signals
  expire even after a phase change. A jump through both levels can schedule
  only the first sale while the full position is held.
- A signal at close t schedules an order for the next 4h close, even if price has
  retreated. At t+1 the graph requires a managed position, unchanged size
  since the signal and fewer than 42 bars since entry. A stop can fill
  intrabar. Even a partial stop fill changes the size and blocks the sale.
  The time stop closes the balance at bar 42. Both checks use `holdBars`.
- The reduce-only market sells use `act.order` with immediate-or-cancel
  instructions. Any unfilled quantity expires on that bar. Only a fill
  advances the phase and resizes the stop to the remaining BTC. The first
  sale fill enables a trail at the close less 2.5 prior ATRs. It can tighten
  on that close and later closes, and resets when the position closes.
- `risk.dailyLoss` blocks arming and entry when realized instrument P&L since
  UTC midnight reaches −250 USDT or worse. It leaves protective exits active.
  This guard cannot cap an individual loss or a mark-to-market drawdown.
- The global bar counter allows entries through close 4,338 of 4,386, leaving
  eight days for liquidation. Recalculate `lastEntryBar` if the replay
  window changes. The hold limit and cutoff are fixed before the run.

## What the Engine recorded

[Engine 1.0.1](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8) · [configuration](backtest.json) · [unmodified report](result.json)

| Measure | Result |
| --- | ---: |
| Input events processed | 4,386 |
| Orders | 97 |
| Fills | 90 |
| Closed positions | 34 |
| Open positions / faulted strategies | 0 / 0 |
| Winners / losers / breakeven | 16 / 18 / 0 |
| Initial balance (USDT) | 100,000 |
| Final balance (USDT) | 100,297.39750825 |
| Gross P&L before commissions (USDT) | 1,318.54362370 |
| Commissions (USDT) | 1,021.14611545 |
| Net P&L (USDT) | +297.39750825 |
| Return | +0.2973975082500% |
| Maximum drawdown (USDT) | 2,823.98164244 |
| Maximum drawdown (%) | 2.7664708105505273612492520400 |

The USDT row includes commissions in net P&L. Gross adds them back once. Drawdown
uses the Engine's marked equity at bar closes. Intrabar losses can be deeper.
The first entry was 2024-01-30 00:00 UTC and the last exit was 2025-12-11 04:00 UTC.
The run disables forced end-of-test liquidation. All orders finished filled or canceled.

## Reading the fills

An independent replay identified 85 setups. Of those, 26 timed out, 25 lost
the trend filter and 34 bought BTC. Nineteen trades took neither partial
exit, eight took only the first and seven took both. The 90 fills comprise
34 buys, 15 first reductions, seven second reductions and 34 final exits.
The final exits split into 27 stops and seven time limits.

All 22 reductions filled one bar after confirmation. Seven filled after
the close had fallen back below the threshold. For example, BTC closed at
49,917.80 on 2024-02-12 at 16:00 UTC, above the 49,667.61 first target.
The 20:00 close was 49,532.03. Fill `T-4` sold 0.10365 BTC at 49,532.02.

Closed-position P&L was +1,355.24267267 USDT in 2024 and −1,057.84516442 USDT
in 2025. These are two slices of a single continuous run. The rules were
not selected by optimizing those annual results.

## What can go wrong

- A single gap can lift both efficiency readings. OBV gives a candle's full
  volume the sign of its close change, even on a very small uptick.
- One bar of lag can miss most of the resumption. Taking profit twice can
  also cut exposure to the few moves that pay for many failed entries.
- Commissions absorbed most of the gross gain. A real spread, order latency
  and market impact can add further cost.
- Stop gaps can exceed the daily threshold. There is no order book, partial
  queue or exchange outage in this test. The 34 round trips are limited evidence.

## Market and execution

- [Binance spot](https://www.binance.com/en/fee/trading) · BTCUSDT · spot, long only, cash account, netting. One dedicated account.
- 4,386 × 4h finalized bars. Opens span [2024-01-01 00:00, 2026-01-01 00:00) UTC.
  Each timestamp is the **exclusive** close boundary. The final close at 2026-01-01 00:00 UTC is included.
- Fixed fee assumptions from the instrument snapshot, maker 10 bp and taker 10 bp on each fill,
  in USDT. The run recorded 0 maker and 90 taker fills.
  Live tiers, discounts and settlement currencies can differ. No rebates.
- The simulated venue walks OHLC, nearer extreme first. Ordinary market orders pay one adverse tick
  (0.01 USDT). A resting stop trades at a continuous crossing or the opening price through a gap.
  A passive limit touch alone earns no fill. Available-size fills share
  1% of bar volume. No fill hit that budget. Fill seed 101, no parameter overrides.
- Instrument precision and minimums are fixed in the replay script. Changes to
  Binance's trading rules over the sample are outside this model.

## Checks and sensitivity

- Replaying only through 2025-01-01 00:00 UTC preserved all 47 fills and 2,195
  USDT equity observations strictly before that boundary. This checks for dependence on later data.
- Reconstructing cash and signed inventory from the fills and marking at each close matched
  all 4,386 reported USDT equity points to the last reported decimal.
- The high-first and low-first runs each gave +297.39750825 USDT net.
  Other intrabar paths remain possible.
- Doubling both venue fee rates gave -723.74860720 USDT net across 90 fills.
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
$example = './examples/community/slx202-v2-efficiency-ratio-trend-scaleout'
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
symbol = "BTCUSDT"
export("binance-spot-BTCUSDT-4h-2024-2025.csv", 4, binance(4),
       "15f555240d6921f29fb5ee9b23d1321b2007c714dc9d41cde5d8a1343b8e86b8",
       "c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0")

(out / "instrument.json").write_text('''{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 5,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.00001",
  "multiplier": "1",
  "lotSize": "0.00001",
  "maxQuantity": "9000.00000",
  "minQuantity": "0.00001",
  "maxNotional": "9000000.00000000 USDT",
  "minNotional": "5.00000000 USDT",
  "maxPrice": "1000000.00",
  "minPrice": "0.01",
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
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog import-csv --path ./catalog --kind bars --file "$dir/binance-spot-BTCUSDT-4h-2024-2025.csv" --timestamp-format unix_ms --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider

dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json"
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json" --catalog ./catalog

$report = './reports/slx202-v2-efficiency-ratio-trend-scaleout/result.json'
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
`d03b2bd0f94ce61245f445686f2f091768ca863ad03d43a3752a76aa4d468c87` after that removal.
The same bytes with LF line endings hash to
`97cb91aec19673c984f804271f809ea07620e15cd7448e9e596a6195d70e42cf`. The comparison with the submission
allows for the host line ending. A failed CSV hash can signal a revised exchange archive.
Stop there and compare inputs before interpreting any difference in results.
