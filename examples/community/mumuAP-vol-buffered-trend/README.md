# mumuAP-vol-buffered-trend

A long-only, unleveraged trend rule for the BTCUSDT spot market on 4-hour bars, written as a version 2 strategy
document (`strategy.json`). It is a low-turnover rule: 22 round trips in almost seven years.

## The idea

Own BTC while it trades above its 100-day trend, and leave when the trend is clearly broken. The only part that is
not the usual "close below the moving average" exit is the size of the break. A fixed 2% or 5% distance below the
average is too tight when BTC moves 8% a day and too loose when it moves 1%, so the exit distance is a multiple of
the market's own recent range: the exit line is `EMA(100 days) - 3 x ATR(6)` on 4-hour bars. In violent markets the line sits
further from the average, so ordinary swings do not shake the position out; in quiet markets it sits close, so a real
turn is acted on early.

## What it trades

- Market: Binance spot BTCUSDT (`bx-market:v2/BINANCE/BTCUSDT`), cash account, USDT quote, no leverage, no shorting.
- Candles: 4-hour bars, evaluated once per bar close.
- Entry: the bar closes above the EMA of 600 bars (600 x 4h = 100 days), and the strategy is flat. Market buy.
- Exit: the bar closes below `EMA(600) - atrMult x ATR(6)` (ATR(6) computed on 4-hour bars, which spans 24 hours of candles), and the strategy holds
  a position. Market sell of the whole position (`act.close`).
- Position size: 95% of the free USDT balance at entry (`percentOfBalance`). No pyramiding, no partial exits.
- Risk rules: there is no separate stop order; the volatility-buffered exit is the stop. The account is never
  leveraged, so the worst case on one trade is the distance from entry to the exit line, plus the gap past it.
- Parameters (all in `strategy.json`): `emaPeriod` 600, `atrPeriod` 6, `atrMult` 3, `sizePct` 95.
  They are round numbers (100 days, 6 four-hour bars, 3 ATR). No optimiser or parameter search was run; before settling on 3 ATR
  I compared 2, 3 and 4, and the neighbouring settings are all reported under Robustness.

It is not a copy of any shipped example: `examples/reference/ema-cross.json` crosses two EMAs on a minute series;
this one uses a single slow trend line on 4-hour bars, a volatility-scaled exit distance and a spot cash account.

## Files

- `strategy.json`: the strategy document (validated with `bytex documents validate`).
- `backtest.json`: the backtest configuration of the headline run (BINANCE venue, cash account, 10,000 USDT,
  instrument maker and taker fee 0.1%, `barExecution: ohlcPath`, 2020-01-01 to 2026-12-01).
- `result.json`: the engine's result of `backtest.json`.
- `backtest-stress.json`: the same run with a flat 0.2% fee on every fill (double the fee, standing in for fee plus slippage).
- `backtest-neighbours.json`: five runs with one parameter changed each (an array configuration).
- `btcusdt.instrument`: the instrument definition for `catalog add-instrument`. It is deliberately not named `*.json`
  so that `ShippedExampleTests`, which reads every `*.json` under `examples/` as a configuration or a document, does not take
  it for a strategy.
- `fetch-data.py`: downloads and checks the public data and writes the CSV (Python 3.8+, standard library only).

## Data

Binance public data archive, spot monthly klines, BTCUSDT 4h, 2020-01 to 2026-11: 83 zip files, 15,155 bars, first bar
opens 2020-01-01 00:00 UTC, last bar closes 2026-11-30 23:59:59.999 UTC.
`fetch-data.py` downloads each zip, checks it against the SHA-256 digest Binance publishes next to it
(`.zip.CHECKSUM`), converts the microsecond timestamps used from 2025 on to milliseconds, stamps each bar with its close
time (open + 4h - 1 ms) and writes one CSV. The CSV is not committed (it is public data you can rebuild); its SHA-256
is `5da3300c0b1f23dc3fb5218d20fa55edd7f24c5355ab5a34194701bec897933c`.

Two details about the source data. The Binance archive is missing one 4-hour bar: the one that opens at
2020-02-19 12:00 UTC (a regular grid would hold 15,156 bars, the files hold 15,155). It falls inside the 600-bar EMA
warm-up, before the first trade on 2020-04-23, so its effect on the result is negligible. `fetch-data.py` checks that
bar times increase but does not check for gaps. Also, 9 source bars carry a close time earlier than open + 4h - 1 ms
(Binance maintenance or shortened candles; for example the bar opening 2020-02-19 08:00 UTC closes at 11:35:32 UTC).
`fetch-data.py` stamps every bar with open + 4h - 1 ms, so those 9 bars are stamped later than their recorded close
time and never earlier, which keeps a bar from being seen before it has finished. All 9 are in 2020-2021, and only
the first (2020-02-19) is inside the warm-up; the others move the bar's timestamp by at most about 4 hours.

## Reproduce

Engine: commit `a0e400c` (main when this was written), .NET SDK 10.0.405. From the repository root:

```sh
python3 examples/community/mumuAP-vol-buffered-trend/fetch-data.py
# prints "15155 bars written ..." and the sha256 above
dotnet run --project src/Bytex.Cli -c Release -- catalog add-instrument --path ./catalog --file examples/community/mumuAP-vol-buffered-trend/btcusdt.instrument
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file data-vol-buffered-trend/BTCUSDT-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/mumuAP-vol-buffered-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/mumuAP-vol-buffered-trend/backtest.json --output ./reports
```

The run takes about three seconds and writes `reports/vol-buffered-trend-4h-full/result.json`. To compare it with the
committed one (only the three timing fields differ):

```sh
python3 -c "import json;a=json.load(open('reports/vol-buffered-trend-4h-full/result.json'));b=json.load(open('examples/community/mumuAP-vol-buffered-trend/result.json'));[d.pop(k) for d in (a,b) for k in ('runStarted','runFinished','elapsedSeconds')];print('identical' if a==b else 'DIFFERENT')"
```

The extra runs use the same commands with `backtest-stress.json` and `backtest-neighbours.json`.

## Figures (USDT, 10,000 USDT start, from `result.json`)

- Ending balance 171,329.46 USDT (+1,613.29%), flat at the end, nothing open.
- 22 closed positions, 8 winners and 14 losers (win rate 36.4%), 44 orders, commissions 5,082.53 USDT.
- Profit factor 2.66, Sharpe 1.00, Sortino 1.59 (engine figures).
- Maximum drawdown as the engine reports it: 71,170.16 USDT, 31.38% of the peak at that point (peak 226,814 on
  2025-08-14, trough 155,644 on 2026-08-19). Measured as a percentage of the running peak on the same equity curve, the
  deepest fall is 39.7% (94,767 down to 57,122, ending 2023-01-12). Both are from `equityCurves`.
- In the market 1,520 of 2,525 days (60%). Longest trade 2020-04-23 to 2021-05-17 (+469%). The first trade is on
  2020-04-23 because the 100-day EMA needs 600 bars before it is ready.
- Buy and hold of the same bars (first close 7,225.01 to last close 59,612.76, no fees): +725%, deepest fall 77.0%.
  So the rule earned about 2.2 times as much as holding with less than half the drawdown over this sample, but it
  trailed holding in the strongest years.

Calendar years (strategy = change in the equity curve over the year; buy and hold = change in close):

- 2020: strategy +269.8%, buy and hold +300.3% (the strategy sat out Jan to Apr while the EMA warmed up)
- 2021: strategy +86.1%, buy and hold +59.8%
- 2022: strategy -16.3%, buy and hold -64.2%
- 2023: strategy +74.0%, buy and hold +155.6%
- 2024: strategy +92.5%, buy and hold +121.3%
- 2025: strategy -14.0%, buy and hold -6.3%
- 2026 (to November): strategy +3.3%, buy and hold -32.0%

## Robustness

- Double fees (0.2% on every fill, `backtest-stress.json`): +1,545.37%, max drawdown 32.31%, Sharpe 0.98.
- One parameter changed at a time (`backtest-neighbours.json`), ending balance and return:
  - atrMult 2: 198,705.75 (+1,887.06%), 26 trades, max drawdown 29.17%
  - atrMult 4: 140,382.59 (+1,303.83%), 19 trades, max drawdown 36.54%
  - emaPeriod 300 (50 days): 102,599.14 (+925.99%), 46 trades, max drawdown 34.63%
  - emaPeriod 1200 (200 days): 109,444.86 (+994.45%), 16 trades, max drawdown 35.06%
  - atrPeriod 18 (18 four-hour bars): 193,709.05 (+1,837.09%), 21 trades, max drawdown 28.94%
  All five stay well above buy and hold (+725%) with smaller drawdowns, which is why the headline set was not tuned further.

## Limits

- 22 trades is a small sample. By profit amount, the two best trades (2023-10-16 to 2024-06-24, +80,033.02 USDT, and 2024-09-17 to 2025-02-26,
  +54,492.27 USDT) made 83.39% of the net profit. The 2020-04-23 to 2021-05-17 trade is the best by return (+469%),
  not by profit amount (+44,578.53 USDT). The four best trades made 134% of the net
  profit: the other 18 trades together lost money. A trend rule pays for many small
  losses with a few very large wins; if BTC stops trending, the result would look very different. This is a documented rule and a reproducible backtest, not a
  forecast.
- No parameter search was run, but 2020-2026 is one path of one asset, and I looked at the buy-and-hold curve before
  choosing the horizon. Treat the headline figure as the best case of one sample.
- Market orders submitted at a bar close fill at that bar's close in this configuration, which is kinder than waiting
  for the next open. The double-fee run is a rough allowance for that. There is no market-impact model.
- Spot BTCUSDT only. No funding, no borrowing, no shorting.
- AI use: yes, AI tools helped write this entry. The commands above were run on Ubuntu with .NET SDK 10.0.405, the
  headline backtest was run twice with identical output apart from the timing fields, and every figure in this file
  was checked against `result.json`.
