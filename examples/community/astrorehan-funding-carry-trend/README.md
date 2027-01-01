# Funding carry and the SOL perpetual trend

When funding is positive, longs pay shorts. When it is negative, shorts pay longs. A strong trend can be expensive to follow if other traders are already paying heavily to hold the same side. This compiled C# strategy uses recent settlements to decide whether to follow a move in Bybit's linear `SOLUSDT-PERP` and how much to risk.

## Trading rules

1. **Find a new trend.** On each four-hour close, subtract the 42-bar EMA (one week) from the 12-bar EMA (two days). The signal is long at or above half an 18-bar Wilder ATR, short at or below minus half an ATR, and neutral in between. Enter only when the signal changes to long or short while flat. A skipped signal needs a fresh transition before another attempt.
2. **Check who pays.** `OnFundingRate` keeps the last three consecutive eight-hour rates. Multiply their mean by +1 for longs or −1 for shorts to get the cost per settlement. Reject a cost of **1 basis point or more**. The gate skipped seven long signals and one short signal in this replay. A missing settlement clears the window on the next update. While the window is incomplete or the latest rate is more than eight hours old, the strategy flattens and waits.
3. **Size the order.** Risk 0.5% of the current USDT balance over a distance of three ATRs. For positive cost, multiply that budget by `1 − cost / (2 × 0.0001)`. A side receiving funding gets the full budget. Divide by the stop distance, cap notional at half the balance, round down to 0.1 SOL and check contract limits. Hold one position at a time.
4. **Manage the exit.** The initial stop is three ATRs from the signal close. Exit on a close through the stop or when the EMA spread reaches zero or reverses against the position. Otherwise ratchet the stop from each close, using 1.5 ATRs when the holding becomes crowded and three ATRs otherwise. The stop never loosens. It is evaluated at bar closes, so losses can exceed the risk budget. Cancel orders and flatten from `2025-12-31T20:00:00Z` onward, leaving one bar for execution. Shutdown also cancels, flattens and unsubscribes.

## Replay inputs

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. The UTC window **(2025-01-01T00:00:00Z, 2026-01-01T00:00:00Z]** contains 2,190 bar closes starting at 04:00 UTC and 1,095 settlements starting at 08:00 UTC. Both streams end at midnight on January 1, 2026.

`Fetch.cs` calls Bybit's public V5 `/v5/market/kline` and `/v5/market/funding/history` through `BybitHistory` with `category=linear` and `symbol=SOLUSDT`. It checks every timestamp before publishing a fresh archive. It pins the observed [contract filters](https://api.bybit.com/v5/market/instruments-info?category=linear&symbol=SOLUSDT) and [lowest risk tier](https://api.bybit.com/v5/market/risk-limit?category=linear&symbol=SOLUSDT) for the whole replay, including the 0.01 USDT tick, 5 USDT minimum notional and 1% initial / 0.5% maintenance margin. Historical changes to these terms are outside this model.

The account starts with 10,000 USDT at 1× leverage. The simulator uses an OHLC path, 1% bar volume limit, 100 ms latency, one adverse tick per market fill and seed 42. Maker/taker fees are 2/5.5 basis points. All fills were taker fills. Four-hour bars cannot reproduce the order book or price changes during those 100 ms.

At equal timestamps the configuration feeds the bar **first**. The venue uses that close as a proxy for the funding mark and settles the position held before the delayed order fills. The new rate can first affect a trading decision four hours later.

## Verified 2025 result

| Measure | Value |
| --- | ---: |
| Orders / fills | 74 / 74 |
| Closed trades / still open | 37 / 0 |
| Long / short trades | 17 / 20 |
| Winners / losers | 21 / 16 |
| Commissions | 24.68009280 USDT |
| Trading P&L after commissions | +433.78990720 USDT |
| Funding credits / debits | 256 / 293 |
| Funding received / paid | 11.74215379 / 19.24610016 USDT |
| Net funding on 549 payments | −7.50394637 USDT |
| **Final flat account equity** | **10,426.28596083 USDT** |
| **Account return including funding** | **+4.2628596083%** |
| Engine `returnPercent` | +4.33789907200% |
| Engine maximum drawdown | 211.70686275 USDT (1.9930594009886628588567359400%) |
| Engine Sharpe ratio | 1.0246967453598763 |

At this commit, `totalPnl` already includes commissions. The engine's equity curve ends at 10,433.78990720 USDT and excludes funding, as do its return, drawdown and Sharpe (daily returns annualized with √252). Funding was a net cost despite the gate. The account reconciles as `10000 + 433.78990720 − 7.50394637 = 10426.28596083` USDT. This is one year on one market. It does not establish that the filter improves future returns.

## Reproduce

Run from the repository root in Bash with the .NET 10 SDK (tested on 10.0.116), `flock`, `sha256sum` and Python 3. Public data access requires no credentials. Start without `catalog/` or `obj/recheck/` under this example. The fetcher refuses to append.

```bash
set -euo pipefail
ex=examples/community/astrorehan-funding-carry-trend
flock -o ~/.bytex-build.lock dotnet build src/Bytex.Cli --configuration Release --disable-build-servers -warnaserror
flock -o ~/.bytex-build.lock dotnet build "$ex" --configuration Release --disable-build-servers -warnaserror
export PATH="$PWD/src/Bytex.Cli/bin/Release/net10.0:$PATH"

flock -o ~/.bytex-build.lock dotnet run --file "$ex/Fetch.cs" --configuration Release --disable-build-servers -- "$ex/catalog"
bytex catalog check --path "$ex/catalog"
bytex catalog info --path "$ex/catalog"
flock -o ~/.bytex-build.lock dotnet run --file "$ex/Fetch.cs" --configuration Release --disable-build-servers -- "$ex/obj/recheck"
for dir in "$ex/catalog" "$ex/obj/recheck"; do
  sha256sum "$dir"/bars/*/segments/*.parquet "$dir"/funding/*/segments/*.parquet "$dir"/instruments/*.json
done
cmp "$ex"/{catalog,obj/recheck}/bars/*/segments/*.parquet
cmp "$ex"/{catalog,obj/recheck}/funding/*/segments/*.parquet
cmp "$ex"/{catalog,obj/recheck}/instruments/*.json
```

The archive assigns new segment IDs on each fetch. Compare the payloads by kind. Both fetches produced these SHA-256 digests.

| Payload | SHA-256 |
| --- | --- |
| Four-hour bars, Parquet | `e90fbebeb1e61cf90f00c963f48fc45d9f51b0e497defafed1d43aadbd988628` |
| Eight-hour funding, Parquet | `9418ff759bff9b99d75104bcab7bbcca568e1e35470383996ddfba1e7d8bc48b` |
| Instrument JSON | `6bf3387f6886aa944629105dca1dcfefb04948952de88ad1fe38a71cac3babd2` |

Save the first result before the second run writes to the same run ID. Compare both to the submitted `result.json`, excluding only the three wall-clock fields and keeping the original decimal precision.

```bash
bytex --plugins examples/community/astrorehan-funding-carry-trend/bin/Release/net10.0 backtest --config examples/community/astrorehan-funding-carry-trend/backtest.json --output ./reports > "$ex/obj/run1.log" 2>&1
cp reports/sol-funding-carry-2025/result.json "$ex/obj/first.json"
bytex --plugins examples/community/astrorehan-funding-carry-trend/bin/Release/net10.0 backtest --config examples/community/astrorehan-funding-carry-trend/backtest.json --output ./reports > "$ex/obj/run2.log" 2>&1
grep 'Skipped crowded' "$ex/obj/run2.log"

python3 - "$ex/obj/first.json" reports/sol-funding-carry-2025/result.json "$ex/result.json" <<'PY'
import hashlib, json, sys
from decimal import Decimal
from pathlib import Path

def stable(path):
    timing = (b'  "runStarted":', b'  "runFinished":', b'  "elapsedSeconds":')
    return b''.join(line for line in Path(path).read_bytes().splitlines(True)
                    if not line.startswith(timing))

a, b, submitted = map(stable, sys.argv[1:])
assert a == b == submitted
r = json.loads(a, parse_float=Decimal)
c, = r["currencies"]
net = sum(p["amount"] for p in r["funding"])
fees = sum(Decimal(f["commission"].split()[0]) for f in r["fills"])
assert r["iterations"] == 3285 and not r["faultedStrategies"]
assert r["totalOrders"] == len(r["fills"]) == 74
assert r["trades"]["closedPositions"] == 37 and r["trades"]["openPositions"] == 0
assert "funding" in r["applied"] and len(r["funding"]) == 549
assert net == Decimal("-7.50394637") and fees == c["totalCommissions"]
assert c["startingBalance"] + c["totalPnl"] + net == c["endingBalance"]
print(hashlib.sha256(a).hexdigest(), net, c["endingBalance"], c["currency"])
PY

flock -o ~/.bytex-build.lock dotnet test tests/Bytex.Cli.Tests --configuration Release --disable-build-servers --filter "FullyQualifiedName~PublicSurfaceTests|FullyQualifiedName~TestSuiteAuditTests"
```

The SHA-256 of the remaining bytes is `f0649f98e5dd79c5c966c2f13062de545f7b0b07e9c7b3685d4b01a14866edf4`. The submitted result retains all three timing fields.

As a control, remove funding from a temporary configuration. The same 2,190 bars should produce zero orders because the funding window never fills.

```bash
python3 - "$ex" <<'PY'
import json, subprocess, sys
from pathlib import Path

ex = Path(sys.argv[1])
config = json.loads((ex / "backtest.json").read_text())
config["data"] = [s for s in config["data"] if s["dataKind"] == "bars"]
path = ex / "obj/bars-only.json"
path.write_text(json.dumps(config))
subprocess.run(["bytex", "--plugins", ex / "bin/Release/net10.0", "backtest",
                "--config", path, "--output", ex / "obj"], check=True)
r = json.loads((ex / "obj/sol-funding-carry-2025/result.json").read_text())
assert r["iterations"] == 2190 and not r["faultedStrategies"] and r["totalOrders"] == 0
PY
```
