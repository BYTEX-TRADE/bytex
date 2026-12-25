# ETH Dual-Clock Variance-Ratio Regime Adapter

**slx202 · Native C# plugin · Binance USD-M ETHUSDT perpetual · 2025**

Does a move tend to continue for four hours, or come back? The hourly return
process chooses the trade. Persistence permits a break of the prior day's
four-hour range. Reversal permits a fade only after an extreme starts to unwind.
Both books can buy or sell, but only one can own a position at a time.

[Plugin and settings](Plugin.cs) · [signal model](RegimeModel.cs) ·
[orders and risk](RegimeAdapter.cs) · [independent replay check](verify.py)

## From observations to orders

1. At hourly boundary t, read the model through t−1h. Submit any market order at t,
   then ingest the hourly bar stamped t. A 4h close stamped 12:00 can first cause
   an order at 13:00. Reversing the input series order produced the same report
   after removing the three timing fields. The simulator matches the finest
   time series, so the 4h bars do not replay past highs and lows.
2. On a week of 168 one-hour log returns, estimate the
   [Lo–MacKinlay overlapping variance ratio](https://pages.stern.nyu.edu/~jhasbrou/SternMicroMtg/Old/SternMicroMtg2014/Papers/HFvola4-18-14.pdf#page=14)
   with horizon q = 4. Center each return by the sample mean to obtain x.
   Divide the sum of x² by 167 for the one-period variance. For the second
   variance, square each sum of four adjacent x, total all 165 squares and
   divide by 4 × 165 × (1 − 4/168). Divide this second variance by the first.
   The single-scale Hurst proxy is H = 0.5 + ln(VR) / (2 ln 4) for positive VR.
   The switch uses VR directly. This is a descriptive statistic with no
   significance test or claim of long memory.
3. VR above 1.10 selects trend. VR below 0.90 selects fade. Between the two
   thresholds keep the last state, initially flat. An effectively zero return
   variance clears classification. The 10% band limits switching near one.
4. **Trend.** On a new 4h close only, buy above the maximum high of the six
   preceding 4h bars or sell below their minimum low. Freeze that broken
   boundary. Exit on a subsequent 4h close back inside it, or after 48 hours.
5. **Fade.** Score each hourly close against the preceding 24 closes using their
   arithmetic mean and sample standard deviation. Buy when z returns from ≤ −2
   into (−2, −1]. Sell when z returns from ≥ 2 into [1, 2). Freeze the signal's
   mean. Exit on an hourly close reaching it, or after 12 hours. A flat reference
   window scores zero.
6. **Shared exits.** A regime change closes the incumbent before the new book can
   trade. A stop inside an hour blocks re-entry at that close. Exit signals use
   the same one-hour delay as entries. Elapsed-time exits, the scheduled cutoff,
   and resting venue stops are independent of signal confirmation. The cutoff
   starts 2025-12-31 00:00 UTC, reserving a full day for liquidation.

## Position risk

The hourly Wilder ATR uses 24 completed bars. Round 3 ATR for trend or 2 ATR
for fade **up** to the next tick. Call the resulting distance D and the prior
close P. Size in ETH is the smaller of 250 / (D + 0.001 P + 0.02) and
15,000 / P, rounded down to 0.001 ETH. The first estimate includes two taker
fees and two ticks. Skip orders below the instrument minimums. Record P as
the sizing reference. Submit an IOC market entry and place a reduce-only
stop-market order D from its actual fill. A refused stop requests a market exit.
There is no pyramiding or simultaneous long and short exposure.

These are estimates at decision time. The largest entry actually traded
15,315.05256 USDT. The largest realized loss was 250.10182061 USDT.
The simulation uses a linear contract with unit multiplier and a fixed margin
snapshot. Missing or inconsistent hourly and four-hour clocks fail the replay.

## What the Engine recorded

[Engine 1.0.1](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8) · [configuration](backtest.json) · [unmodified report](result.json)

| Measure | Result |
| --- | ---: |
| Input events processed | 10,950 |
| Orders | 792 |
| Fills | 584 |
| Closed positions | 292 |
| Open positions / faulted strategies | 0 / 0 |
| Winners / losers / breakeven | 136 / 156 / 0 |
| Initial balance (USDT) | 100,000 |
| Final balance (USDT) | 100,407.28636477 |
| Gross P&L before commissions (USDT) | 3,487.18232000 |
| Commissions (USDT) | 3,079.89595523 |
| Net P&L (USDT) | 407.28636477 |
| Return | 0.40728636% |
| Maximum drawdown (USDT) | 5,452.57070368 |
| Maximum drawdown (%) | 5.1921123166908241337643817100 |

The USDT row includes commissions in net P&L. Gross adds them back once. Drawdown
uses the Engine's marked equity at bar closes. Intrabar losses can be deeper.
The first entry was 2025-01-08 21:00 UTC and the last exit was 2025-12-29 13:00 UTC.
The run disables forced end-of-test liquidation. All orders finished filled or canceled.

## Where the return came from

The denominator is 8,566 classified hourly decisions before the cutoff. The
first 169 hours supply the initial 168 returns and the last 25 stamps are
reserved for the cutoff. A trade belongs to its entry state.

| Entry state | Hours | Occupancy | Trades | Fees (USDT) | Net P&L (USDT) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Trend | 4,161 | 48.5758% | 90 | 650.31626957 | −2,265.24582957 |
| Fade | 4,405 | 51.4242% | 202 | 2,429.57968566 | 2,672.53219434 |

The independent audit reconstructs the signals, sizes, stop prices and exits.
It found 41 failed breaks, 84 stops, 97 time exits, 10 regime flips and
60 returns to the frozen mean. There were 135 longs and 157 shorts. All
292 resting stops were either filled (84) or canceled (208).

## What can go wrong

- The trend book lost money here. The fade book paid most of the fees and can
  keep buying a falling market or selling a squeeze. A one-hour delay can miss
  the entire rebound.
- Overlapping returns share observations. One jump can affect classification
  for a week, and the band can retain a stale state. Only one historical year
  is shown. No parameter search or out-of-sample performance claim is made.
- Only candle data are supplied. No historical funding, mark-price stream,
  spread, depth, network latency or liquidation tiers are replayed. An average
  extra cost of one basis point on 6,159,791.91054 USDT of turnover would
  consume more than the full net gain.
- Stops can gap. This research example starts flat on a dedicated account,
  requires both complete feeds and has no live restart reconciliation.

## Market and execution

- [Binance USD-M](https://www.binance.com/en/fee/futureFee) · ETHUSDT-PERP · linear perpetual, margin account, netting, 1× requested leverage. One dedicated account.
- 8,760 × 1h, 2,190 × 4h finalized bars. Opens span [2025-01-01 00:00, 2026-01-01 00:00) UTC.
  Each timestamp is the **exclusive** close boundary. The final close at 2026-01-01 00:00 UTC is included.
- Fixed fee assumptions from the instrument snapshot, maker 2 bp and taker 5 bp on each fill,
  in USDT. The run recorded 0 maker and 584 taker fills.
  Live tiers, discounts and settlement currencies can differ. No rebates.
- The simulated venue walks OHLC, nearer extreme first. Ordinary market orders pay one adverse tick
  (0.01 USDT). A resting stop trades at a continuous crossing or the opening price through a gap.
  A passive limit touch alone earns no fill. Available-size fills share
  1% of bar volume. No fill hit that budget. Fill seed 101, no parameter overrides.
- Instrument precision and minimums are fixed in the replay script. Changes to
  Binance's trading rules over the sample are outside this model.

## Checks and sensitivity

- Replaying only through 2025-07-01 00:00 UTC preserved all 280 fills and 4,343
  USDT equity observations strictly before that boundary. This checks for dependence on later data.
- Reconstructing cash and signed inventory from the fills and marking at each close matched
  all 8,760 reported USDT equity points to the last reported decimal.
- Forcing the high first gave 407.28636477 USDT net. Forcing the low first gave
  407.28636477 USDT net. Other intrabar paths remain possible.
- Doubling both venue fee rates gave -2,672.60959054 USDT net across 584 fills.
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
$example = './examples/community/slx202-perp-mtf-hurst-regime-adapter'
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
endpoint = "https://fapi.binance.com/fapi/v1/klines"
symbol = "ETHUSDT"
export("binance-usdm-ETHUSDT-1h-2025.csv", 1, binance(1),
       "373980b74e2eda9ee68bdd8345c7baed7a04529877320dda11589f59921f0bea",
       "c0085235ef12d28d8e4b93618c0666ea4e0b93f9e8ed320465a4e02dc467a782")
export("binance-usdm-ETHUSDT-4h-2025.csv", 4, binance(4),
       "12833523e5d710ba5ec9da56ccf4cab3898abf46848d467725e812d343ba9e08",
       "125a5dd1ef782c293b1b2fce0bb7f70aaa6050a95d3d26d4294ed322dbd5d417")

(out / "instrument.json").write_text('''{
  "kind": "CryptoPerpetual",
  "id": "bx-market:v2/BINANCE/ETHUSDT-PERP",
  "rawSymbol": "ETHUSDT",
  "assetClass": "crypto",
  "instrumentClass": "swap",
  "quoteCurrency": "USDT",
  "baseCurrency": "ETH",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 3,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.001",
  "multiplier": "1",
  "lotSize": "0.001",
  "maxQuantity": "10000.000",
  "minQuantity": "0.001",
  "minNotional": "20.00000000 USDT",
  "maxPrice": "306177.00",
  "minPrice": "39.86",
  "marginInit": 0.05,
  "marginMaint": 0.025,
  "marginSource": "venueWideDefault",
  "makerFee": 0.0002,
  "takerFee": 0.0005,
  "eventTime": 0,
  "createdTime": 0
}''', encoding="ascii")
'@ | python - "$dir"

dotnet restore src/Bytex.Cli
dotnet build src/Bytex.Cli --no-restore
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog add-instrument --path ./catalog --file "$dir/instrument.json"
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog import-csv --path ./catalog --kind bars --file "$dir/binance-usdm-ETHUSDT-1h-2025.csv" --timestamp-format unix_ms --instrument bx-market:v2/BINANCE/ETHUSDT-PERP --candle-series bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/1/last/provider
dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll catalog import-csv --path ./catalog --kind bars --file "$dir/binance-usdm-ETHUSDT-4h-2025.csv" --timestamp-format unix_ms --instrument bx-market:v2/BINANCE/ETHUSDT-PERP --candle-series bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider

dotnet build "$example/Slx202PerpHurstRegime.csproj" -o "$dir/plugins"

$report = './reports/slx202-perp-mtf-hurst-regime-adapter/result.json'
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$dir/plugins" backtest --config "$example/backtest.json" --output ./reports
Copy-Item -LiteralPath $report -Destination "$dir/first.json"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$dir/plugins" backtest --config "$example/backtest.json" --output ./reports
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
python "$example/verify.py" "$dir" "$report"
```

The two local reports must match byte for byte after removing only `runStarted`,
`runFinished` and `elapsedSeconds`. The Windows replay produced SHA-256
`37ebc0afd1f782d46c23dfe794016d48cb4bf252d5696b11254bb43cafe79d42` after that removal.
The same bytes with LF line endings hash to
`03a6ca2795e9b9af51ab10f9fe6c3f5e7fcf025979782c05885d1ae3f1c9039e`. The comparison with the submission
allows for the host line ending. A failed CSV hash can signal a revised exchange archive.
Stop there and compare inputs before interpreting any difference in results.
