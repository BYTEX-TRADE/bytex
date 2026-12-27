# Bollinger band reversion

A mean-reversion entry on a five-minute chart: buy when the close drops out of the
lower Bollinger band, sell when it comes back through the middle. It is the other side
of the breakout idea - instead of betting that a move continues, it bets that a stretch
away from the average is paid back.

## Market and timeframe

- Instrument: `bx-market:v2/BITGET/BTCUSDT`, Bitget spot BTC/USDT.
- Data: real Bitget candles, not generated. 25,920 five-minute bars covering
  2026-09-28T14:50Z to 2026-12-27T14:45Z (90 days), pulled from Bitget's public
  `GET /api/v2/spot/market/history-candles` and imported into the catalog with
  `catalog import-csv`.
- Bars: 5 minutes, the provider series itself.
- Long only, one position at a time, one instrument.

## Rules

| | |
| --- | --- |
| Entry | close crosses **below** the lower Bollinger band (20 periods, 2 standard deviations), judged on the bar close |
| Exit | close crosses **above** the middle band (the 20-period mean), judged on the bar close |
| Size | fixed 0.1 BTC per entry |
| Risk | `act.order` is `onlyWhenFlat`, so no averaging down and no second position; `risk.cooldown` blocks a new entry for 6 bars after any close, so a falling market is not bought bar after bar |

There is no stop loss on purpose: the exit is the mean reversion itself. That is the
weakness of the idea and the README says so rather than hiding it - a band reversion
strategy that keeps buying into a trend is exactly how this family of strategies dies,
and the cooldown only slows that down.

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/renggo897-band-reversion/strategy.json

# 4. the run
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/renggo897-band-reversion/backtest.json --output ./reports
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
| Orders / positions | 1,002 orders, 501 positions (all closed) |
| Win rate | 7.4 % (37 winners, 464 losers), average hold 1 h 12 m |
| USDT total PnL | **-16,885.07 (-16.89 %)**, all realised |
| Commissions | 6,835.20 USDT |
| Max drawdown | 16,907.13 (16.91 %), Sharpe -22.70, profit factor 0.02 |
| BTC account | 10.00 -> 10.00 (no position open at the end) |

The run loses badly, and the reason is the one the rules invite. Over those 90 days BTC
fell from about 82,900 to about 49,950, so a strategy that buys every stretch below the
lower band was buying a falling market 501 times: it exits at the middle band, which in a
downtrend sits above the price only briefly, and takes the next dip on the way down. Only
37 of the 501 exits came back far enough to clear the entry. Commissions of 6,835 are
part of the -16,885, not the whole of it: the gross loss is about -10,050.

On the generated random walk this entry lost 0.48 %; on real Bitget candles it loses
16.89 %. That gap is the useful result. The entry needs a regime filter - the sibling
`renggo897-supertrend-flip` uses a 200-period EMA for exactly this reason - and until it
has one, this is a losing strategy with a clear diagnosis, not an edge.

## Parameters

| Name | Default | Range | What it does |
| --- | --- | --- | --- |
| `period` | 20 | 5-200 | Bollinger period |
| `k` | 2 | 0.5-5 | band width in standard deviations |
| `cooldownBars` | 6 | 0-200 | bars blocked after any close |
