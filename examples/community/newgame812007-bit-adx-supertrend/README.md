# Supertrend with an ADX filter (BTCUSDT, 4 hours)

**Idea.** Ride trends, but only the ones that are really there. The Supertrend gives the direction; ADX
says whether the market is trending at all, and +DI over -DI says the trend is up. The Supertrend alone
flips constantly in a range, and every flip costs two taker fees; the ADX filter is there to skip most of
those.

**Market.** Binance spot BTCUSDT, long only, 4-hour candles, evaluated at each candle close.

**Entry.** All three must hold at a close, and the strategy must be flat:

- Supertrend(10, 3) direction is up;
- ADX(14) is above 20;
- +DI(14) is above -DI(14).

Then a market buy of a fixed 0.1 BTC.

**Exit.** Whichever comes first:

- the Supertrend flips down at a close: market sell of the whole position;
- the protective stop: 3 × ATR(14) under the fill, placed at the venue when the position opens;
- the trail: once the trade is 1R in profit the stop trails 3 × ATR behind the close and never loosens.

**Sizing and risk.** Fixed 0.1 BTC per trade, one position at a time, no pyramiding, no leverage (cash
account). A full stop-out costs 3 × ATR(14) × 0.1 BTC plus fees.

All five numbers (`stPeriod`, `stMult`, `adxMin`, `stopAtr`, `size`) are document parameters and can be
overridden from a backtest configuration.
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
(cd raw && sha256sum -c ../examples/community/newgame812007-bit-adx-supertrend/data-checksums.txt && for z in *.zip; do unzip -oq $z; done)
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
$BX documents validate --document examples/community/newgame812007-bit-adx-supertrend/strategy.json --catalog ./catalog
$BX backtest --config examples/community/newgame812007-bit-adx-supertrend/backtest.json --output ./reports
```

The run writes `reports/adx-supertrend/result.json`; rerunning it reproduces `result.json` here figure for figure
(the backtest is deterministic). Paths in `backtest.json` are relative to the repository root.

## Result

100,000 USDT start, Binance taker fee 0.1 % on every fill, simulated book depth and partial fills.

| Figure | Value |
|---|---|
| Period | 2023-01-01 00:00 → 2026-11-30 20:00 UTC |
| Positions | 114 (44 winners, 70 losers, win rate 38.6 %) |
| Fills | 228 |
| Ending balance | 99,570.95 USDT |
| Total P&L | −429.05 USDT (−0.43 %) |
| Commissions | 1,572.76 USDT |
| Max drawdown | 5,430.72 USDT (5.17 %) |
| Profit factor | 0.97 |
| Average winner / loser | +366.62 / −236.57 USDT |
| Largest winner / loser | +2,045.14 / −751.65 USDT |

Read honestly: before fees the strategy made about +1,144 USDT, and fees took all of it and a little
more. It does what a trend filter is supposed to do (winners are 1.5× the size of losers, trades last
about five and a half days on average), but at a fixed 0.1 BTC it does not beat the cost of trading on
this period. The figures are a reproducible baseline, not a recommendation.
