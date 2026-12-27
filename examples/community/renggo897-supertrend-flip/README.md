# Supertrend flip in an uptrend

A trend-following entry on a fifteen-minute chart: take the Supertrend flip up, but only
while price is above a long moving average, and leave on the flip back down. It is the
opposite family to the band-reversion entry in `renggo897-band-reversion`: this one pays
for a move that keeps going, that one pays for a move that comes back.

## Market and timeframe

- Instrument: `bx-market:v2/BITGET/BTCUSDT`, Bitget spot BTC/USDT.
- Data: real Bitget candles, not generated. 25,920 five-minute bars covering
  2026-09-28T14:50Z to 2026-12-27T14:45Z (90 days), pulled from Bitget's public
  `GET /api/v2/spot/market/history-candles` and imported into the catalog with
  `catalog import-csv`.
- Bars: 15 minutes, aggregated by the engine from the five-minute provider series.
- Long only, one position at a time, one instrument.

## Rules

| | |
| --- | --- |
| Entry | close crosses **above** the Supertrend line (10 periods, multiplier 3) **and** close is above the 200-period EMA, judged on the bar close |
| Exit | close crosses **below** the Supertrend line |
| Size | fixed 0.1 BTC per entry |
| Risk | `act.order` is `onlyWhenFlat`, so no adding to a losing position; `risk.cooldown` blocks a new entry for 4 bars after any close, which keeps a whipsaw at the flip from re-entering on the next bar |

The EMA filter is the risk rule that matters: without it the strategy takes every flip,
including the ones against the larger trend. There is no stop loss beyond the Supertrend
line itself, which is a volatility-scaled trailing level - when the trend turns, that line
is where the position leaves.

## Reproduce it

Engine commit `0cc833d` (2026-12-22), .NET SDK 10.0.405.

```sh
# 1. the data: Bitget spot BTCUSDT, 5-minute candles, 90 days, paged 200 at a time
python3 - <<'PY'
import json, time, urllib.request
rows, step = {}, 300_000
end = (int(time.time() * 1000) // step) * step
start = end - 90 * 86_400_000
cursor = end
while cursor > start:
    url = ("https://api.bitget.com/api/v2/spot/market/history-candles"
           f"?symbol=BTCUSDT&granularity=5min&endTime={cursor}&limit=200")
    for c in json.load(urllib.request.urlopen(url, timeout=20))["data"]:
        rows[int(c[0])] = c[1:6]
    cursor -= 200 * step
with open("btcusdt_5m.csv", "w") as f:
    for ts in sorted(rows):
        if ts >= start:
            f.write(",".join([str(ts), *rows[ts]]) + "\n")
PY

# 2. the catalog: instrument, then the CSV
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file ./bitget-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file ./btcusdt_5m.csv --kind bars --instrument bx-market:v2/BITGET/BTCUSDT \
  --candle-series bx-candle:v2/BITGET/BTCUSDT/minute/5/last/provider \
  --no-header --timestamp-format unix_ms \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 3. the document passes the same validator CI uses
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/renggo897-supertrend-flip/strategy.json

# 4. the run
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/renggo897-supertrend-flip/backtest.json --output ./reports
```

`./bitget-btcusdt.json` is the instrument definition the engine's own
`catalog fetch-instruments` writes for Bitget spot: id `bx-market:v2/BITGET/BTCUSDT`,
2 price decimals, 6 size decimals, 0.1 % maker and taker. `catalog/` and `reports/` are
not part of this entry.

## The result

`result.json` is the engine's own output from that run. Figures to check:

| | |
| --- | --- |
| Period | 2026-09-28T14:50Z to 2026-12-27T14:45Z, 25,920 five-minute bars |
| Orders / positions | 90 orders, 45 positions (all closed) |
| Win rate | 28.9 % (13 winners, 32 losers), average hold 9 h 05 m |
| USDT total PnL | **-1,159.54 (-1.16 %)**, all realised |
| Commissions | 604.67 USDT |
| Max drawdown | 1,549.68 (1.55 %), Sharpe -3.37, profit factor 0.44 |
| BTC account | 10.00 -> 10.00 (no position open at the end) |

This is a losing run on real data, and the fees are the reason rather than the rules: the
trades are worth roughly -555 USDT before the 604.67 USDT of commission, so the signal is
close to break-even and the 0.1 % taker fee on 90 orders decides the sign. A 28.9 % win
rate is what a trend follower looks like - it wins small and often loses less than it wins,
except here it does not win often enough to pay for the trading.

The window is also a one-way market: BTC fell from about 82,900 to about 49,950 over those
90 days. A long-only trend follower that is out of the market most of the time has little
to catch, and the 45 flips it did take are mostly the counter-trend bounces inside that
fall. On the generated series this strategy made +3.02 %; on 90 days of real Bitget candles
it loses 1.16 %. The honest reading is that the rules behave as designed and the edge is
not demonstrated.

## Parameters

| Name | Default | Range | What it does |
| --- | --- | --- | --- |
| `stPeriod` | 10 | 2-100 | Supertrend ATR period |
| `stMultiplier` | 3 | 0.5-10 | Supertrend ATR multiple |
| `emaPeriod` | 200 | 20-500 | trend filter |
| `cooldownBars` | 4 | 0-100 | bars blocked after any close |
