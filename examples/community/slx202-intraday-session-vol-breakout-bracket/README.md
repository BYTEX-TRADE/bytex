# UTC opening ranges with volatility-gated brackets

**Binance spot · AVAXUSDT and ETHUSDT · hourly · 2025**

Each market gets one opportunity per eight-hour UTC session. An unusually narrow prior session qualifies the next opening range. The second hour determines whether to wait for the first breakout or bid a retest of an already broken high. Every entry uses a native linked bracket. The position must be closed by its session boundary.

The [replay](result.json) lost **1,144.79560206 USDT**. Europe accounted for 925.53018665 USDT of that loss. Asia had positive gross P&L but its fees exceeded the gain. The three names are fixed UTC research windows, independent of daylight saving or exchange opening times.

## Which sessions traded?

A bar closing exactly at 08:00 belongs to Asia, 16:00 to Europe and 00:00 to the preceding US window. The rule is `session start = floor((close timestamp − 1 ns) / 8h) × 8h`. [The independent replay](verify.py) checks that each exit stayed in the entry session.

| UTC window | Brackets | StopLimit entries filled | Limit entries with fills | All fills | Canceled orders | Expired orders | Positions closed |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Asia 00–08 | 33 | 7 | 12 | 38 | 67 | 0 | 19 |
| Europe 08–16 | 46 | 19 | 16 | 70 | 80 | 0 | 35 |
| US 16–24 | 21 | 6 | 7 | 26 | 45 | 0 | 13 |
| Total | 100 | 32 | 35 | 134 | 192 | 0 | 67 |

| Window | Stop exits | Profit exits | Boundary sales | Gross USDT | Fees USDT | Net USDT |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Asia | 9 | 4 | 6 | +66.81309100 | 130.20438142 | −63.39129042 |
| Europe | 22 | 2 | 11 | −678.17319500 | 247.35699165 | −925.53018665 |
| US | 4 | 1 | 8 | −69.72132500 | 86.15279999 | −155.87412499 |
| Total | 35 | 7 | 25 | −681.08142900 | 463.71417306 | **−1,144.79560206** |

### Why 134 fills but 133 orders marked filled?

The 100 brackets produced 300 orders, plus 25 market sales at session close. Thirty-three entry orders never traded and were canceled with their two children. One AVAX limit on 5 April filled **171.46 of 180.18 AVAX**. The remaining 8.72 AVAX was canceled. Both exits resized to 171.46 and the stop closed that position. The entry belongs in both the fill count and the cancellation count. Of the 134 protective legs attached to actual positions, 42 filled and 92 were canceled. For each of the 25 boundary sales the strategy first canceled both remaining exits.

## Full account

The [unaltered Engine result](result.json) covers **17,520 bar events** from 2025-01-01 01:00 to 2026-01-01 00:00 UTC inclusive. Each feed has 8,760 closes spaced 1 hour apart. All fills are simulated on real exchange candles.

| Measure | Value |
| --- | ---: |
| Starting USDT | 100,000.00 |
| Ending USDT | 98,855.20439794 |
| Net P&L, USDT | -1,144.79560206 |
| Commissions, USDT | 463.71417306 |
| Maximum sampled drawdown, USDT | 1,187.24151418 |
| Maximum sampled drawdown, % | 1.18677314 |
| Orders / fills | 325 / 134 |
| Closed / open positions | 67 / 0 |
| Winning / losing / flat closes | 17 / 50 / 0 |
| Faulted strategies / liquidations | 0 / 0 |

The [configuration](backtest.json) uses netting, the tick-size walk between OHLC anchors, zero added latency, seed 101, available-size fills capped at 1% of bar volume, no fills on an exact limit touch and one adverse tick on plain market orders. One AVAX entry hit that cap and the remaining quantity was canceled. Commissions settle in USDT. The Engine samples equity once per timestamp after all feeds have updated. Intrabar losses can be larger. The strategy sets the session cutoff and `closePositionsAtEnd` is false. No parameter overrides or performance-based selection of a test period were used.

A single cash account pays [Binance spot](https://www.binance.com/en/fee/trading) commissions of 10 bp for both maker and taker fills, with no discounts. The 35 retest buys and seven profit limits supplied liquidity. The 32 stop-limit buys, 35 triggered stops and 25 market sales took liquidity. AVAX uses a 0.001 USDT tick and 0.01 lot, ETH a 0.01 tick and 0.0001 lot. AVAX contributed −225.01420747 USDT after 179.32493747 fees over 58 fills. ETH contributed −919.78139459 USDT after 284.38923559 fees over 76 fills.

## How the bracket works

1. **Freeze the regime.** [SessionHistory](SessionHistory.cs) stores 25 consecutive prior hourly bars per market. It ignores revisions, duplicates and stale observations. At the first hour close, **before including that hour**, compute `RV24 = sqrt(sum of 24 squared simple returns)`. Scale to eight hours with `σ = RV24 / √3` and set `U = previous close × σ`. Require σ between 0.4% and 6% and the range of the previous eight bars at most `1.0 × U`. A gap resets that market's window and initiates a cleanup.
2. **Choose the entry.** The first hour defines high H and low L. Require `0 < H − L ≤ U`. After the second hour, let the breakout level be H plus 0.05U rounded upward to a tick. A close at or above that level posts a retest `Limit` at H. Otherwise the second high must still be below the level and its close at least the midpoint of the opening range. In this case post a `StopLimit` with that trigger and a 0.1R collar rounded up. A break that faded by the decision close is skipped. Both types can first fill during hour three.
3. **Size.** [SessionVolStrategy](SessionVolStrategy.cs) takes `R = max(H − L, U/2)` rounded upward. The reference is H for a retest or the trigger for a stop-limit. Put the initial stop R below the reference and the profit limit 1.5R above it, rounding profit distance up. Divide 50 USDT risk by `R + collar + one tick + two taker fees at the worst entry price`. Cap by the lesser of 5,000 USDT and 98% of free cash, including entry costs. Floor to lots and require at least 10 USDT at the stop. A gap can exceed planned risk.
4. **Manage the linked orders.** The native GTD parent activates two reduce-only children. A filled exit cancels its sibling. Cancel a partial parent remainder at the first observed close to prevent the bracket covering more than was bought. From a close at least 0.5R above the reference, use `ModifyOrder` to raise the native `StopMarket` trigger to that close less R if higher. The new trigger applies prospectively. There were 15 raises across 13 brackets.
5. **End the session.** Cancel an unfilled parent at hour seven to reserve the last hour for protection. At the eighth close, withdraw the remaining orders and sell any position still open at market. All three legs use a GTD fallback one nanosecond after that close. On Engine 1.0.3 a deadline exactly at the close can expire the other market’s protection before its final bar is processed. The fallback lets both markets finish that bar in either feed order. Pending cleanup blocks new risk.

## Execution sensitivity

`tickSizePath` walks the Engine's synthetic route in minimum tick increments. It visits the extreme nearer the open first, breaking ties using the close. The 250,000-step ceiling exceeds the longest observed walk of 181,132 steps. This prevents a large jump straight to an extreme when activating the children. It cannot recover the true order of trades. Continuous stop-market crossings execute at the trigger under the Engine's stop-fill model. A gap can give a worse price. The ordinary boundary market orders have one adverse tick of slippage.

| Separate replay | Net USDT |
| --- | ---: |
| Leave the initial stop fixed | −1,110.37353757 |
| Jump between the four OHLC anchors | −1,127.14141392 |
| Force the high first, then the low | −1,171.13581548 |
| Force the low first, then the high | −1,127.14141392 |
| Double both execution fees, same sizing inputs | −1,608.50977508 |

The trailing rule cost 34.42206449 USDT relative to a fixed stop on this path. Reversing the feeds preserved the economic trades and equity curve while changing identifiers and ordering at shared timestamps. A replay ending at 2025-07-01 00:00 UTC matched the first 68 fills and the preceding equity curve. The verifier derives every bracket from prior bars, walks qualifying sessions in integer ticks and checks the fill time, price, quantity, final stop, commissions and session ledger.

## What can go wrong

- A stop-limit can trigger without buying. A passive retest may fill just as the breakout fails. Partial entries have exposure before their protective children are released.
- The sequence of highs, lows and fills within an hour is unknown. One percent of hourly volume might never be available at a specific price. A close-based stop cannot undo an earlier loss.
- The one-nanosecond offset relies on the simulator’s clock. Live venues may round expiry times and differ in cancel acknowledgments, recovery and linked order support. A halt or missing bar can delay a session exit. This example assumes a continuous historical replay.
- With only 67 closed positions, individual sessions contain little evidence. None of the reported execution variations produced a profit.

## Reproduce on BYTEX Engine 1.0.3

Use the repository root with this directory present and the Engine pinned to [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e). Use a .NET 10 SDK and Python 3.11+ with assertions enabled, no additional Python packages. In one Bash session, start without `catalog` or `reports`. The submitted run used .NET SDK 10.0.405 on Windows.

### Download, verify and import

The public sources are [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints). No account key is needed. The script keeps the exchange decimal strings, checks the entire UTC grid, writes ASCII with CRLF and verifies **both** SHA-256 hashes per series. Adding 3,600,000 milliseconds to each opening timestamp gives the exclusive close. Only these close-stamped files enter the catalog. A changed response fails verification. The instrument definitions freeze tick sizes, quantity increments and fees for this experiment.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
example=examples/community/slx202-intraday-session-vol-breakout-bracket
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
verify("binance-spot-AVAXUSDT-1h-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "AVAXUSDT"),
       "858b4904143ca34d38c6522a273f981f4cb220510f2df550641a4acfc0e9f223",
       "80a7962f57f5bc1b9d5cca50f6a40757fe52b4f6123a32c825f3a9df96d04c3c")
verify("binance-spot-ETHUSDT-1h-2025.csv",
       klines("https://data-api.binance.vision/api/v3/klines", "ETHUSDT"),
       "cd103ed6aeef140ef786f5b8f5cd9abb706041fcae842df8a9d93753e17bdc74",
       "7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d")

(out / "AVAXUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/AVAXUSDT","rawSymbol":"AVAXUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"AVAX","settlementCurrency":"USDT","isInverse":false,"pricePrecision":3,"sizePrecision":2,"priceIncrement":"0.001","sizeIncrement":"0.01","multiplier":"1","lotSize":"0.01","maxQuantity":"90000.00","minQuantity":"0.01","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"10000.000","minPrice":"0.001","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")

(out / "ETHUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/ETHUSDT","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":4,"priceIncrement":"0.01","sizeIncrement":"0.0001","multiplier":"1","lotSize":"0.0001","maxQuantity":"9000.0000","minQuantity":"0.0001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/AVAXUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-AVAXUSDT-1h-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/AVAXUSDT" \
  --candle-series "bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-ETHUSDT-1h-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider"
```

### Run twice and audit

```bash
dotnet build "$example/Slx202SessionVolBracket.csproj" -o "$tmp/plugins"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output "$tmp/repeat"
python "$example/verify.py" "$tmp" ./reports "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

[verify.py](verify.py) compares the two new reports byte for byte after deleting only `runStarted`, `runFinished` and `elapsedSeconds`. It permits a line-ending conversion only for the comparison with the saved report. Both Engine 1.0.3 runs used the close-stamped CSVs verified against the hashes above and matched. The SHA-256 after excluding the three lines was `6be4248ba1e2e3456896b1500009d4b284a52d20e62a7bdbbfc812f1da19081e` with CRLF and `ea292eaec777c89535409ffec3fb2ed2894e0baf3763cdb8b0691473a52c305a` with LF. The saved file keeps the timing fields. The plugin compiled with zero warnings or errors and the filtered suite passed all 22 tests.

### Repeat the execution controls

```bash
python - "$example" "$tmp" <<'PY'
import json, subprocess, sys
from pathlib import Path
example, tmp = map(Path, sys.argv[1:])
for mode in ("static", "ohlcPath", "highFirst", "lowFirst", "double"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    v = cfg["venues"][0]
    if mode == "static":
        cfg["strategies"][0]["payload"]["trail"] = False
    elif mode == "double":
        v["fees"].update(maker=0.002, taker=0.002)
    else:
        v["barExecution"] = mode
    path = tmp / (mode + ".json")
    path.write_text(json.dumps(cfg), encoding="ascii")
    subprocess.run(["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll", "--plugins",
                    tmp / "plugins", "backtest", "--config", path, "--output", tmp / mode],
                   check=True)
    res = tmp / mode / cfg["engine"]["runId"] / "result.json"
    r = json.loads(res.read_bytes())
    assert not r["faultedStrategies"] and not r["trades"]["openPositions"]
    print(mode, next(c["totalPnl"] for c in r["currencies"] if c["currency"] == "USDT"))
PY
```
