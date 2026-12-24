# Weekday US-session trend continuation (`OKX` `BTC-USDT`, 1h)

A long-only intraday trend strategy for OKX BTC-USDT spot on hourly bars, written as a BYTEX v2 strategy document (`strategy.json`). It only opens positions on weekdays while the US cash session is open, and it is flat again before that session ends.

## Trading idea

Crypto trades around the clock, but a large share of directional flow and liquidity arrives when US markets are open. The idea is to take part only in hourly uptrends that resume during that window, and to avoid holding BTC through the thinner overnight and weekend hours, when a trend entry has no session flow behind it.

The entry needs all of these on the same hourly close:

1. **Weekday US session.** The bar time is between 14:00 and 21:00 UTC, Monday to Friday (`cond.time.window`). 14:00 UTC is 09:00 in New York during standard time and 10:00 during daylight time, so the window covers the US cash session in both.
2. **Trend up.** `EMA(20) > EMA(50)` and the close is above `EMA(50)`.
3. **Resumption.** The close crosses back above `EMA(20)` (`cond.cross`, direction `above`), so the entry follows a pullback to the fast average rather than chasing an extended move.
4. **Trending market.** `ADX(14) >= 20`.
5. **Time left in the session.** The bar is not one of the last 3 hourly bars of the 14:00–21:00 window (`cond.time.session`, phase `close`), so a new position has room before the session exit.
6. **Risk gates.** No entry during the 3-bar cooldown after any closed position (`risk.cooldown`, `afterAnyClose`), and no entry once the day's loss reaches 3% of the balance (`risk.dailyLoss`).

## Position sizing and risk rules

- **Sizing:** `riskPercent` with 1% of the balance at risk between the signal price and a stop 1.5 × ATR(14) below it, capped at 40% of the free quote balance.
- **Protection (`risk.exit`):** initial stop 1.5 × ATR(14) below the entry, profit target at 2.5 R, and an ATR trailing stop of 1.5 × ATR(14) that starts after 1 R. A time stop closes the position after 8 bars.
- **Session exit:** when the bar time is outside the weekday 14:00–21:00 window, `act.close` closes any open position. In this run every session exit happened at 21:00 UTC, and no position was held overnight or on a weekend.
- **Direction:** long only, one position at a time (`onlyWhenFlat`).

## Specification

| Item | Value |
| --- | --- |
| Market | `bx-market:v2/OKX/BTC-USDT` (spot) |
| Candle series | `bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider` |
| Data window | 2025-01-01 00:00 UTC to 2025-12-31 23:00 UTC (8,760 hourly bars, bar open times) |
| Starting balance | 10,000 USDT |
| Fill model | `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42` |
| Fees | flat 0.10% (`percent`, `0.001`) |
| Engine | commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (`main`, Engine 1.0.1) |

## Reproduce the run

Run everything from the repository root. No API key is needed; the download uses OKX's public `history-candles` endpoint.

### 1. Download the 2025 OKX BTC-USDT hourly bars

Save the script below as `fetch_okx.py`:

```python
import json, time, urllib.request, hashlib, sys, datetime
inst, bar, start, end, out = sys.argv[1:6]
to_ms = lambda s: int(datetime.datetime.fromisoformat(s.replace('Z', '+00:00')).timestamp() * 1000)
s, e = to_ms(start), to_ms(end)
rows, cursor = {}, e
while cursor > s:
    url = f"https://www.okx.com/api/v5/market/history-candles?instId={inst}&bar={bar}&after={cursor}&limit=100"
    d = json.load(urllib.request.urlopen(urllib.request.Request(url, headers={'User-Agent': 'bytex-community-strategy/1.0'}), timeout=30))
    if d.get('code') != '0':
        raise SystemExit(d)
    batch = d['data']
    if not batch:
        break
    oldest = min(int(c[0]) for c in batch)
    for c in batch:
        ts = int(c[0])
        if s <= ts < e and c[8] == '1':
            rows[ts] = [str(ts), c[1], c[2], c[3], c[4], c[5]]
    if oldest >= cursor:
        break
    cursor = oldest
    time.sleep(0.12)
keys = sorted(rows)
csv = 'timestamp,open,high,low,close,volume\n' + ''.join(','.join(rows[k]) + '\n' for k in keys)
open(out, 'w').write(csv)
fmt = lambda ms: datetime.datetime.fromtimestamp(ms / 1000, datetime.timezone.utc).isoformat()
print(out, 'bars', len(keys), 'first', fmt(keys[0]), 'last', fmt(keys[-1]), 'sha256', hashlib.sha256(csv.encode()).hexdigest())
```

```bash
python3 fetch_okx.py BTC-USDT 1H 2025-01-01T00:00:00Z 2026-01-01T00:00:00Z ./okx_btcusdt_1h_2025.csv
```

Expected output: `bars 8760`, first `2025-01-01T00:00:00+00:00`, last `2025-12-31T23:00:00+00:00`, SHA-256 `c4d0ad2e6fb48180a08b8c4340f1fb446f2e4de44e069d48f708c1b734046a1b`. The download was repeated and produced the same checksum.

### 2. Build the catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./okx_btcusdt_1h_2025.csv \
  --kind bars --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Validate and backtest

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/zeqing8-weekday-us-session-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/zeqing8-weekday-us-session-trend/backtest.json --output ./reports
```

The engine writes `./reports/zeqing8-weekday-us-session-trend/result.json`. The submitted `result.json` comes from that run, and a second run reproduced every field except the wall-clock `runStarted`, `runFinished` and `elapsedSeconds`.

## Reported figures (`result.json`)

All money amounts are in **USDT**.

| Figure | Value |
| --- | --- |
| Bars processed (`iterations`) | 8,760 |
| Orders / positions | 81 orders / 23 positions, all closed |
| Exit reasons | 12 closed by the session exit, 10 by the stop, 1 at the target |
| Entry times | Monday to Friday only, between 14:00 and 18:00 UTC |
| Winners / losers | 9 / 14 (win rate 39.13%) |
| Starting balance | 10,000.00 USDT |
| Ending balance | 9,510.87794485 USDT |
| Realized P&L | −489.12205517 USDT (−4.89%) |
| Commissions | 176.99330303 USDT |
| Maximum drawdown | 668.41901046 USDT (6.63%) |
| Profit factor | 0.269 |
| Average winner / average loser | +19.99769506 USDT / −47.79295076 USDT |

**Honest reading of the result.** On 2025 hourly BTC data this rule set lost money after fees. The session, weekday, ADX and late-session filters did what they were written to do: every entry fell inside the weekday US window, and the filters cut the trade count from 58 to 23 compared with the same rules without the ADX and late-session filters. They did not produce a positive expectancy on this sample. The entry is a pullback inside an hourly trend, and with a 1.5 ATR stop the average winner (+20 USDT) was smaller than the average loser (−48 USDT). Treat this as a tested hypothesis with a negative result, not as a profitable system. The risk controls kept the loss and drawdown bounded.
