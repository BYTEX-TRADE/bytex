# Daily channel breakout, held for weeks

A slow trend-following entry on the daily chart: buy when the close takes out the highest
close-and-high of the last twenty days while price is above its 100-day average, and leave
when the close drops below the lowest low of the last ten days. It trades a handful of times
a year and holds for weeks, which is the point: the two faster entries in this folder
(`renggo897-band-reversion` on five minutes, `renggo897-supertrend-flip` on fifteen) trade
hundreds of times in ninety days, and at 0.1 % a side the commission is what decides their
sign. Here commission is a quarter of the gross result rather than more than all of it.

## Why the edge might exist

Not a combination of indicators, one idea: **trends persist longer than a random walk says
they should.** The explanations that survive scrutiny are slow information diffusion (a
large buyer works an order over weeks, not minutes), the tendency of volatility to cluster
so a move that starts keeps going, and the behaviour of a market where most participants
are long-only and react to the same headlines at different speeds. The 100-day average is
there to keep the strategy out of bear regimes where a twenty-day breakout is usually the
last gasp of a bounce, and the ten-day exit is there to give a winner room: a five-day exit
turns a three-week trend into a fee-paying round trip.

## Market and timeframe

- Instrument: `bx-market:v2/BITGET/BTCUSDT`, Bitget spot BTC/USDT.
- Data: real Bitget candles. 24,000 one-hour bars from 2024-04-01T15:00Z to
  2026-12-27T14:00Z - two years and nine months, which covers a rally to about 96,000, a
  fall to about 50,000 and the chop in between. Pulled from Bitget's public
  `GET /api/v2/spot/market/history-candles` and imported with `catalog import-csv`.
- Bars: one day, aggregated by the engine from the hourly provider series.
- Long only, one position at a time, 0.5 BTC per entry.

## Rules

| | |
| --- | --- |
| Entry | close crosses **above** the twenty-day Donchian upper channel (current bar excluded, so the bar can break it) **and** close is above the 100-day EMA, judged on the daily close |
| Exit | close crosses **below** the ten-day Donchian lower channel |
| Size | fixed 0.5 BTC per entry |
| Risk | `act.order` is `onlyWhenFlat`; `risk.cooldown` blocks a new entry for 2 bars after any close |

There is no stop loss in the usual sense: the ten-day channel is the stop, and it is wide on
purpose. A tight stop on a daily trend follower is a machine for paying commission.

## Reproduce it

Engine commit `0cc833d` (2026-12-22), .NET SDK 10.0.405.

```sh
# 1. the data: Bitget spot BTCUSDT, hourly candles, 1000 days, paged 200 at a time
python3 - <<'PY'
import json, time, urllib.request
rows, step = {}, 3_600_000
end = (int(time.time() * 1000) // step) * step
start = end - 1000 * 86_400_000
cursor = end
while cursor > start:
    url = ("https://api.bitget.com/api/v2/spot/market/history-candles"
           f"?symbol=BTCUSDT&granularity=1h&endTime={cursor}&limit=200")
    for c in json.load(urllib.request.urlopen(url, timeout=20))["data"]:
        rows[int(c[0])] = c[1:6]
    cursor -= 200 * step
with open("btcusdt_1h.csv", "w") as f:
    for ts in sorted(rows):
        if ts >= start:
            f.write(",".join([str(ts), *rows[ts]]) + "\n")
PY

# 2. the catalog: instrument, then the CSV
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file ./bitget-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file ./btcusdt_1h.csv --kind bars --instrument bx-market:v2/BITGET/BTCUSDT \
  --candle-series bx-candle:v2/BITGET/BTCUSDT/hour/1/last/provider \
  --no-header --timestamp-format unix_ms \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 3. the document passes the same validator CI uses
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/renggo897-regime-breakout/strategy.json

# 4. the run
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/renggo897-regime-breakout/backtest.json --output ./reports
```

`./bitget-btcusdt.json` is the instrument definition the engine's own
`catalog fetch-instruments` writes for Bitget spot: id `bx-market:v2/BITGET/BTCUSDT`,
2 price decimals, 6 size decimals, 0.1 % maker and taker. `catalog/` and `reports/` are not
part of this entry.

## The result

`result.json` is the engine's own output from that run. Figures to check:

| | |
| --- | --- |
| Period | 2024-04-01T15:00Z to 2026-12-27T14:00Z, 24,000 hourly bars |
| Orders / positions | 24 orders, 12 positions (all closed) |
| Trades per year | 4.4 - twelve round trips in two years and nine months |
| Win rate | 41.7 % (5 winners, 7 losers), average hold 25 days 6 h |
| USDT total PnL | **+3,465.40 (+3.47 %)**, all realised |
| Commissions | 1,060.89 USDT - 23 % of the gross result of 4,526 |
| Max drawdown | 18,246.00 (15.32 %), Sharpe 0.15, profit factor 1.17 |
| BTC account | 10.00 -> 10.00 (no position open at the end) |

What the figures say, without dressing them up: the idea is **positive but thin**. Profit
factor 1.17 means the winners are only 17 % bigger than the losers in total, and a return of
3.47 % over nearly three years against a 15.32 % drawdown is a poor reward for the risk - one
bad stretch would erase it. Five winners out of twelve is what trend following looks like
(most trades lose a little, a few pay for all of them), but with twelve trades in three
years the sample is too small to claim the edge is measured rather than hoped for.

Two things worth stating because they cut against the entry:

- **It is parameter-sensitive.** The same rules with a thirty-day channel and a fifteen-day
  exit, over the same data, return +0.02 % - break-even. The twenty/ten setting is the one
  in the classic rule set, not one chosen after looking at this chart, but a neighbour that
  flat means the result is not robust.
- **The position is large.** 0.5 BTC is 25-48 % of the 100,000 USDT account at the prices in
  this window, which is why a 3.47 % gain comes with a 15.32 % drawdown. At 0.1 BTC - the
  size the two faster entries use - the same run returns +0.69 % with a 3.51 % drawdown,
  because commission scales with size too.

Where it does what it was built to do: commission is 23 % of the gross result instead of
more than all of it, and the strategy is in the market for 25 days at a time rather than
minutes.

## Parameters

| Name | Default | Range | What it does |
| --- | --- | --- | --- |
| `channelPeriod` | 20 | 10-60 | days in the breakout channel |
| `exitPeriod` | 10 | 5-40 | days in the exit channel |
| `regimePeriod` | 100 | 50-300 | EMA the entry must be above |
| `cooldownBars` | 2 | 0-20 | bars blocked after any close |
