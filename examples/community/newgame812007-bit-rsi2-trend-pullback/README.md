# RSI(2) pullback in an uptrend (BTCUSDT, 4 hours)

**Idea.** Buy short, sharp dips, but only inside an uptrend. A 2-period RSI reacts to two or three red
candles in a row; on its own it catches falling knives, so a 200-bar average decides whether dips are
worth buying at all. The position is meant to be short-lived: out as soon as the RSI has bounced.

**Market.** Binance spot BTCUSDT, long only, 4-hour candles, evaluated at each candle close.

**Entry.** Both must hold at a close, and the strategy must be flat:

- the close is above SMA(200);
- RSI(2) is below 10.

Then a market buy of a fixed 0.1 BTC.

**Exit.** Whichever comes first:

- RSI(2) rises above 70 at a close: market sell of the whole position;
- the protective stop: 3 × ATR(14) under the fill, placed at the venue when the position opens;
- the time stop: 48 bars (8 days) after entry.

**Sizing and risk.** Fixed 0.1 BTC per trade, one position at a time, no pyramiding, no leverage (cash
account). A full stop-out costs 3 × ATR(14) × 0.1 BTC plus fees.

All seven numbers (`trendPeriod`, `rsiPeriod`, `entryBelow`, `exitAbove`, `stopAtr`, `maxBars`, `size`)
are document parameters and can be overridden from a backtest configuration.
## Data

Binance spot BTCUSDT 4-hour klines, January 2023 to November 2026 (8,580 bars), from Binance's public
archive at `data.binance.vision`. The files are not redistributed here; the commands below fetch exactly
the same ones, and `data-checksums.txt` beside this README holds the SHA-256 of every monthly zip used.

```sh
mkdir -p raw
for y in 2023 2024 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  [ "$y$m" -gt 202611 ] && continue
  f=BTCUSDT-4h-$y-$m.zip
  curl -sfL -o raw/$f https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/$f
done; done
(cd raw && sha256sum -c ../examples/community/newgame812007-bit-rsi2-trend-pullback/data-checksums.txt && for z in *.zip; do unzip -oq $z; done)
# open_time is in milliseconds before 2025 and in microseconds from 2025 on; keep the first six columns
cat raw/BTCUSDT-4h-*.csv | awk -F, '{t=$1; if (t > 100000000000000) t=int(t/1000); print t","$2","$3","$4","$5","$6}' \
  | sort -t, -k1,1n > btcusdt-4h.csv

BX="dotnet run -c Release --project src/Bytex.Cli --"
$BX catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT --base-url https://data-api.binance.vision
$BX catalog import-csv --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
```

`data-api.binance.vision` is Binance's public market-data host; it answers where `api.binance.com`
does not. Only the BTCUSDT definition (tick 0.01, step 0.00001, 0.1 % taker fee) is used.

## Run

From the repository root, after the data step, on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`:

```sh
$BX documents validate --document examples/community/newgame812007-bit-rsi2-trend-pullback/strategy.json --catalog ./catalog
$BX backtest --config examples/community/newgame812007-bit-rsi2-trend-pullback/backtest.json --output ./reports
```

The run writes `reports/rsi2-trend-pullback/result.json`; rerunning it reproduces `result.json` here figure for figure
(the backtest is deterministic). Paths in `backtest.json` are relative to the repository root.

## Result

100,000 USDT start, Binance taker fee 0.1 % on every fill, simulated book depth and partial fills.

| Figure | Value |
|---|---|
| Period | 2023-01-01 00:00 → 2026-11-30 20:00 UTC |
| Positions | 183 (111 winners, 72 losers, win rate 60.7 %) |
| Fills | 366 |
| Ending balance | 97,486.85 USDT |
| Total P&L | −2,513.15 USDT (−2.51 %) |
| Commissions | 2,454.47 USDT |
| Max drawdown | 2,990.49 USDT (2.98 %) |
| Profit factor | 0.75 |
| Average winner / loser | +66.88 / −138.01 USDT |
| Largest winner / loser | +513.74 / −531.46 USDT |

Read honestly: the entry works as intended (six trades in ten win, and they are short, about 20 hours
on average), but the average loser is twice the average winner, and with 0.2 % of round-trip fees the
strategy is roughly flat before costs and loses after them. Neighbouring settings tell the same story:
an entry threshold of 5 or 15 instead of 10, or an exit at 60 or 80 instead of 70, ends between −1,519 and
−2,517 USDT. The figures are a reproducible baseline, not a recommendation.
