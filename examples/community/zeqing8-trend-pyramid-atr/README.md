# ATR-step trend pyramid (`OKX` `ETH-USDT`, 4h)

A long-only trend-following strategy for OKX ETH-USDT spot on 4-hour bars, written as a BYTEX v2 strategy document (`strategy.json`). It opens a position on a Donchian breakout inside a long-term uptrend and adds to it, in smaller steps, only while the trade moves in its favour.

## Trading idea

Trend followers earn most of their return from a few long moves. Buying the whole intended size on the breakout puts the full risk on a signal that often fails. This strategy starts with one unit and adds units only after the price has advanced by one ATR from the first fill, so the larger exposure is only carried by trades that are already working. The add is measured from the first fill price, and the number of adds is capped, so a position cannot grow without limit.

**First unit.** All of these must hold on the same 4-hour close:

1. The close is above the upper band of the Donchian channel of the previous 20 bars (`ind.donchian`, `excludeCurrent: true`), a 20-bar breakout.
2. `EMA(50) > EMA(200)`, the long-term trend filter.
3. The strategy is flat (`data.position`).
4. Risk gates allow it: no entry during the 3-bar cooldown after any closed position (`risk.cooldown`, `afterAnyClose`), and no entry once the day's loss reaches 4% of the balance (`risk.dailyLoss`).

**Adding units.** While the strategy is long, one more unit is bought when all of these hold:

1. The close is at or above the first fill price plus 1.0 × ATR(20).
2. The position has fewer than 2 adds (`data.position` output `adds`), so a position holds at most three units.
3. `EMA(50)` is still above `EMA(200)`.

The add order uses `onlyWhenFlat: false`, which lets it buy while a position is open.

## Position sizing and risk rules

- **Sizing:** each unit uses `riskPercent` with 0.75% of the balance at risk between the signal price and a stop 2.5 × ATR(20) away. The first unit is capped at 25% of the free quote balance and each add at 20%, so a full three-unit position stays within about 60% of the balance.
- **Protection (`risk.exit`):** initial stop 2.5 × ATR(20) from the entry. There is no fixed profit target (`target.unit: none`), because a trend exit should let winners run. An ATR trailing stop of 3.0 × ATR(20) starts after 0.5 R.
- **Trend exits (`act.close`):** the whole position is closed when the close falls below the lower band of the Donchian channel of the previous 10 bars, or when `EMA(50)` falls below `EMA(200)`.
- **Direction:** long only.

## Specification

| Item | Value |
| --- | --- |
| Market | `bx-market:v2/OKX/ETH-USDT` (spot) |
| Candle series | `bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider` |
| Data window | 2024-01-01 00:00 UTC to 2025-12-31 20:00 UTC (4,386 four-hour bars, bar open times) |
| Starting balance | 10,000 USDT |
| Fill model | `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42` |
| Fees | flat 0.10% (`percent`, `0.001`) |
| Engine | commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (`main`, Engine 1.0.1) |

## Reproduce the run

Run everything from the repository root. No API key is needed; the download uses OKX's public `history-candles` endpoint.

### 1. Download the 2024–2025 OKX ETH-USDT 4-hour bars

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
python3 fetch_okx.py ETH-USDT 4H 2024-01-01T00:00:00Z 2026-01-01T00:00:00Z ./okx_ethusdt_4h_2024_2025.csv
```

Expected output: `bars 4386`, first `2024-01-01T00:00:00+00:00`, last `2025-12-31T20:00:00+00:00`, SHA-256 `70ae7b1f7d759fdf5983ae74df39966c39098c4444e63ebcbc60f0a55153f78f`. The download was repeated and produced the same checksum.

### 2. Build the catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./okx_ethusdt_4h_2024_2025.csv \
  --kind bars --instrument bx-market:v2/OKX/ETH-USDT \
  --candle-series bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Validate and backtest

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/zeqing8-trend-pyramid-atr/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/zeqing8-trend-pyramid-atr/backtest.json --output ./reports
```

The engine writes `./reports/zeqing8-trend-pyramid-atr/result.json`. The submitted `result.json` comes from that run, and a second run reproduced every field except the wall-clock `runStarted`, `runFinished` and `elapsedSeconds`.

## Reported figures (`result.json`)

All money amounts are in **USDT**.

| Figure | Value |
| --- | --- |
| Bars processed (`iterations`) | 4,386 |
| Orders / positions | 95 orders / 33 positions, all closed |
| Buy fills | 50: 33 first units and 17 adds |
| Positions with an add | 17 of 33 had two buy fills; none had three |
| Exit reasons | 21 by the stop (including trailed stops), 12 by a trend exit |
| Winners / losers | 7 / 26 (win rate 21.21%) |
| Starting balance | 10,000.00 USDT |
| Ending balance | 12,187.48738974 USDT |
| Realized P&L | +2,187.48738974 USDT (+21.87%) |
| Commissions | 172.65333037 USDT |
| Maximum drawdown | 1,502.87578394 USDT (13.17%) |
| Profit factor | 2.046 |
| Average winner / average loser | +611.24243584 USDT / −80.43114081 USDT |
| Largest winner / largest loser | +1,374.95653362 USDT / −185.77483547 USDT |

**Reading the result.** The profile is the usual trend-following one: most trades lose a small amount at the stop, and a few long winners pay for them. The result comes from one market and one two-year window, with no out-of-sample test, so it is not evidence that the rule will keep working. In this run the second add never happened: 17 positions took one add and none took two. The cap of two adds is therefore a safety limit that this sample did not reach.
