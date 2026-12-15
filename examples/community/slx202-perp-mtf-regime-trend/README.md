# Bi-Directional Perpetual Futures Multi-Timeframe Regime Trend Strategy

**ETHUSDT-PERP · Binance USD-M margin · 4h regime + 1h execution**

Original C# plugin `slx202.perp-mtf-regime-trend` licensed under [Apache-2.0](../../../LICENSE).

The strategy waits for agreement about direction on a four-hour horizon. It then takes one hourly range breakout in that direction. The first break can catch a large move while limiting repeated entries in a mature trend. A partial sale or buyback realizes some profit and leaves a smaller position exposed to continuation.

## 2025 result

[Unedited CLI report](result.json) from [this configuration](backtest.json), Bytex commit [a0e400c3438e29dd0839bca6b081491c097606b2](https://github.com/BYTEX-TRADE/bytex/commit/a0e400c3438e29dd0839bca6b081491c097606b2), Windows, .NET SDK 10.0.405. All amounts are in USDT. The run covers 10,950 bar events and 8,760 hourly equity observations.

| Figure | Value |
|---|---:|
| Starting balance | 100000 |
| Ending balance | 103749.42950730 |
| Net realized P&L | +3749.42950730 |
| Unrealized P&L | 0 |
| Return | +3.749429507300% |
| Commissions already included | 766.69643270 |
| Maximum drawdown | 4924.78098675 |
| Maximum drawdown as a share of peak equity | 4.5445482022667491617498472300% |
| Sharpe / Sortino | 0.5105683946050231 / 0.9339729541826178 |
| Profit factor | 1.2620178272930119026201298034 |
| Expectancy per closed position | 117.169672103125 |
| Largest gain / loss | +2929.24415592 / −2078.25617641 |
| Mean holding time | 119250 seconds |

| Entry side | Closed | Wins | Losses | Scale-outs | Net P&L (USDT) |
|---|---:|---:|---:|---:|---:|
| Long | 11 | 5 | 6 | 5 | +3266.52256509 |
| Short | 21 | 7 | 14 | 7 | +482.90694221 |
| Total | 32 | 12 | 20 | 12 | +3749.42950730 |

The win rate was 37.5%. All 76 orders filled as takers, with 32 entries, 12 partial exits and 32 final exits. No open positions, liquidations, rejected orders or strategy faults remained. Side totals sum `positions[].realizedPnl` by `entrySide`. The 12 positions with three fills each had a scale-out. The other 20 hit their initial close-based stops. The year had no opposite-regime exit before an hourly exit.

For context, a constant unlevered ETH holding priced at the same first and last hourly perpetual closes (3362.90 and 2970.40) returned **−11.67%** before costs. Its worst hourly peak-to-trough decline was **61.81%** (3712.99 to 1417.96). This price-only comparison has continuous exposure. The strategy spends much of the year in cash.

## Trading rules

1. **Determine direction at each 4h close.** Wait for EMA(20), EMA(50), Supertrend(10, 3) and Wilder ADX(14) to initialize. Require ADX ≥ 20. A bullish regime needs fast EMA above slow EMA, positive Supertrend direction and +DI above −DI. A bearish regime reverses all three comparisons. Otherwise classify the market as neutral. Neutral blocks entries and leaves existing stops active.
2. **Enter at a 1h close.** While flat, take at most one filled entry per uninterrupted directional regime. The long trigger is a close above the highest high of the preceding 20 hours with RSI(14) below 75. The short trigger is a close below the preceding 20-hour low with RSI above 25. The Donchian window excludes the signal bar. Both RSI and ATR include it. A regime change resets eligibility. Never re-enter at the exit timestamp. A loss after fees also blocks the next 12 hourly closes.
3. **Size in ETH.** Let `F` be free USDT, `P` the signal close, `M` the contract multiplier (1) and `R = 2 × ATR(14)` on hourly bars, in USDT per ETH. Take the minimum of `0.005 × F / (R × M)`, `1 × F / (P × M)` and the instrument maximum. Floor with `MakeQuantity` to the 0.001 ETH size increment. Skip below 0.001 ETH or 20 USDT. The 1× signal notional cap is separate from the account's 3× leverage.
4. **Protect the trade.** Anchor the initial stop one R below the actual long fill or one R above the short fill. On subsequent hourly closes, exit on a close at or through the stop. An opposite confirmed 4h regime immediately requests a full exit, even between hourly decisions.
5. **Scale out and trail.** At the first hourly close at least 1.8R in profit, reduce by 40% rounded down to the size increment. If either piece would be too small, exit in full. Only a confirmed reduction arms the runner. For a long, raise the stop to the maximum of its old level, entry and the highest post-entry hourly high less 3 current ATRs. For a short, use the minimum of its old level, entry and the lowest post-entry hourly low plus 3 ATRs. Apply this on the reduction and ratchet before testing each following close. The entry candle's earlier extremes never count. Breakeven is the fill price before exit costs.
6. **Submit market orders with immediate-or-cancel duration.** All reductions are reduce-only and reference the position. A partially filled full exit is retried on subsequent hourly closes. The strategy owns one net position and skips new orders while an order is open or in flight.

### Timing and restart behavior

The input timestamp is the **next interval boundary**. For example, the 00:00–04:00 UTC candle first becomes observable at 04:00. Using its opening timestamp would expose its final high, low and close to the 01:00, 02:00 and 03:00 decisions. The CSV loader sets both event and creation time from this field. Bytex sorts by creation time and then input order. The configuration lists 4h first, so the 04:00 hourly decision can use the just-closed 04:00 regime. Entries require the exact latest scheduled 4h timestamp. Older or duplicate bars within each stream are ignored.

The matching engine sees both overlapping bar paths. Stops are strategy thresholds evaluated at hourly closes. This avoids a resting stop matching an earlier extreme when a 4h bar reaches the same instrument. The trade-off is that a price excursion can overshoot the stop before an order is submitted.

`OnSave` writes invariant UTF-8 JSON with Bytex price converters. The checkpoint includes the regime, entry eligibility, timestamps, initial R, stop, high, low, partial-exit flag, outstanding exit intent and cooldown deadline. `OnLoad` replays saved high/low/close samples into fresh indicator state without submitting orders. This preserves the exact recursive seeds at the cost of storage and reload time proportional to elapsed history. Resume with the same parameters, restored account, order and position cache, and contiguous bars. A missing risk checkpoint on an open position triggers a close at the next hourly decision. The standalone backtest starts fresh.

## Reproduce from the repository root

Use a clean checkout of the stated engine revision with this directory present, .NET 10, Python 3 and PowerShell. Start with empty `catalog` and `plugins` directories or an unused working copy. Keep generated data and reports out of the submission.

### 1. Fetch and verify both series

Use [Binance USD-M Futures klines](https://github.com/binance/binance-public-data#futures) for ETHUSDT. The open-time range is 2025-01-01 00:00 UTC inclusive through 2026-01-01 00:00 UTC exclusive. The 8,760 hourly and 2,190 four-hour bars end at 2026-01-01 00:00 UTC. The first closes are 01:00 and 04:00 UTC on January 1, 2025.

The two SHA-256 values per interval below are the open-stamped and close-stamped CSV hashes, in that order, from the dataset manifest. The script checks continuity, converts the exchange's inclusive end to the next millisecond, and writes six columns with CRLF endings and no byte order mark. Import only `csv-closed`.

```powershell
@'
import csv
import hashlib
import json
from decimal import Decimal
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import urlopen

start, end = 1735689600000, 1767225600000
expected = {
    1: ("373980b74e2eda9ee68bdd8345c7baed7a04529877320dda11589f59921f0bea",
        "c0085235ef12d28d8e4b93618c0666ea4e0b93f9e8ed320465a4e02dc467a782"),
    4: ("12833523e5d710ba5ec9da56ccf4cab3898abf46848d467725e812d343ba9e08",
        "125a5dd1ef782c293b1b2fce0bb7f70aaa6050a95d3d26d4294ed322dbd5d417"),
}
for hours in (1, 4):
    step = hours * 3600000
    cursor = start
    rows = []
    while cursor < end:
        query = urlencode(dict(symbol="ETHUSDT", interval=f"{hours}h", limit=1000,
                               startTime=cursor, endTime=min(end, cursor + 1000 * step) - 1))
        with urlopen("https://fapi.binance.com/fapi/v1/klines?" + query, timeout=60) as r:
            batch = json.load(r, parse_float=Decimal)
        if not batch:
            raise ValueError(f"Missing page from {cursor}")
        for k in batch:
            if int(k[0]) != cursor or cursor >= end or int(k[6]) + 1 != cursor + step:
                raise ValueError(f"Unexpected interval at {cursor}")
            rows.append((cursor, *(format(Decimal(v), ".2f") for v in k[1:5]),
                         format(Decimal(k[5]), ".3f")))
            cursor += step
    for offset, folder, sha in zip((0, step), ("csv", "csv-closed"), expected[hours]):
        path = Path(folder) / f"binance-usdm-ETHUSDT-{hours}h-2025.csv"
        path.parent.mkdir(exist_ok=True)
        with path.open("w", encoding="ascii", newline="") as f:
            writer = csv.writer(f, lineterminator="\r\n")
            writer.writerow(("timestamp", "open", "high", "low", "close", "volume"))
            writer.writerows((t + offset, *values) for t, *values in rows)
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        print(path, len(rows), digest)
        if digest != sha:
            raise ValueError(f"Checksum mismatch for {path}")
'@ | python -
if ($LASTEXITCODE) { throw "Data verification failed" }
```

### 2. Build and import

Run the remaining blocks from the repository root in the same shell.

```powershell
$dir = "./examples/community/slx202-perp-mtf-regime-trend"
dotnet build "$dir/Slx202PerpMtfRegimeTrend.csproj" -c Release
if ($LASTEXITCODE) { throw "Plugin build failed" }
dotnet build src/Bytex.Cli -c Release
if ($LASTEXITCODE) { throw "CLI build failed" }
New-Item -Type Directory -Force ./plugins | Out-Null
Copy-Item "$dir/bin/Release/net10.0/Slx202PerpMtfRegimeTrend.dll" ./plugins/
$cli = "./src/Bytex.Cli/bin/Release/net10.0/bytex.dll"
dotnet $cli catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type UsdMFutures --quote USDT
if ($LASTEXITCODE) { throw "Instrument fetch failed" }
foreach ($h in 1, 4) {
    $file = "./csv-closed/binance-usdm-ETHUSDT-${h}h-2025.csv"
    $series = "bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/$h/last/provider"
    dotnet $cli catalog import-csv --path ./catalog --file $file --kind bars --timestamp-format unix_ms --instrument bx-market:v2/BINANCE/ETHUSDT-PERP --candle-series $series
    if ($LASTEXITCODE) { throw "Import failed for $series" }
}
```

Keep **only** `Slx202PerpMtfRegimeTrend.dll` in `./plugins`. The host provides Bytex.Core, Bytex.Indicators and the adapters. Copying the build directory can register plugins twice.

### 3. Run twice and check the reports

```powershell
dotnet $cli --plugins ./plugins backtest --config "$dir/backtest.json" --output ./reports
if ($LASTEXITCODE) { throw "First run failed" }
dotnet $cli --plugins ./plugins backtest --config "$dir/backtest.json" --output ./reports-2
if ($LASTEXITCODE) { throw "Second run failed" }
@'
import hashlib
import json
import re
from decimal import Decimal
from pathlib import Path

name = "slx202-perp-mtf-regime-trend-2025"
a, b = [Path(root, name, "result.json").read_bytes() for root in ("reports", "reports-2")]
def stable(raw):
    data, count = re.subn(rb'(?m)^  "(runStarted|runFinished|elapsedSeconds)": [^\n]*\n', b"", raw)
    if count != 3:
        raise ValueError("Unexpected report layout")
    return data
if stable(a) != stable(b):
    raise ValueError("Runs differ")
print(hashlib.sha256(stable(a)).hexdigest())
report = json.loads(a, parse_float=Decimal)
for side in ("long", "short"):
    pnl = [Decimal(p["realizedPnl"].split()[0]) for p in report["positions"]
           if p["entrySide"] == side and p["side"] == "flat"]
    print(side, len(pnl), "closed,", sum(v > 0 for v in pnl), "wins,", sum(pnl), "USDT")
'@ | python -
if ($LASTEXITCODE) { throw "Report comparison failed" }
```

The repository's standard command for the same run is

```powershell
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/slx202-perp-mtf-regime-trend/backtest.json --output ./reports
```

The report is `reports/slx202-perp-mtf-regime-trend-2025/result.json`. The two runs matched byte for byte after removing only the three timing lines. SHA-256 on Windows with CRLF was `a4c8e4452b681959a90b72f51e239e888ed0d833f22f1a3b6e589ed0527e0483`. Other line endings change the digest. The submitted JSON retains all timing fields.

## Assumptions and limits

- **Execution.** The BINANCE netting margin account starts with 100000 USDT. The venue uses `ohlcPath`, fill seed 42, zero latency, 10% bar participation and one adverse 0.01 USDT tick per market fill. Catalog fees are 0.02% maker and 0.05% taker. Verify these rates, tick and lot sizes when fetching fresh metadata. Same-close fills are optimistic about reaction time and liquidity.
- **Margin.** The illustrative `TieredMarginModel` charges initial / maintenance rates of 5% / 2.5% from 0 USDT, 10% / 5% from 25000 and 20% / 10% from 100000. Bytex also enforces the 3× account leverage constraint on initial margin. Historical Binance account-specific risk brackets were unavailable.
- **Risk.** The 0.5% budget sizes the position. An hourly stop cannot cap realized loss at that amount. The worst loss was 2078.25617641 USDT. The strategy requires the node to be running to act. Equity drawdown at hourly closes omits intrahour extremes.
- **Funding.** This revision of `bytex catalog import-csv` accepts bars, quotes and trades. Funding-rate CSV import is not wired in. The report has no funding events, so perpetual funding payments and receipts are unmodeled.
- **Evidence.** One year and 32 closed positions provide limited evidence. The defaults were fixed for this run without parameter optimization. In particular, the short side contributed only 482.90694221 USDT after commissions.
- **Repository tests.** At the pinned commit, `ShippedExampleTests` needs [PR #5](https://github.com/BYTEX-TRADE/bytex/pull/5) to recognize community `result.json` reports. It otherwise reads the report as a strategy document and rejects `runId`. The original report is included as required by the [community guide](../README.md).
