# Keltner breakout with momentum confirmation (BTCUSDT, 4 hours)

**Idea.** A volatility-channel breakout. The Keltner channel is an EMA with bands a fixed number of ATRs
away, so a close above the upper band means price moved further than recent volatility explains: the
start of a move worth following. A positive 20-bar rate of change confirms the breakout points in the
direction of the recent trend. The trade is left to run until price falls back to the channel's middle
line, the point where the breakout has clearly failed or the move has faded.

**Market.** Binance spot BTCUSDT, long only, 4-hour candles, evaluated at each candle close.

**Entry.** Both must hold at a close, and the strategy must be flat:

- the close is above the upper Keltner band (EMA(20) + 2 × ATR(10));
- ROC(20), the percentage change over 20 bars, is above 0.

Then a market buy of a fixed 0.1 BTC.

**Exit.** Whichever comes first:

- the close falls below the Keltner middle line (the EMA(20)): market sell of the whole position;
- the protective stop: 2.5 × ATR(14) under the fill, placed at the venue when the position opens.

**Sizing and risk.** Fixed 0.1 BTC per trade, one position at a time, no pyramiding, no leverage (cash
account). A full stop-out costs 2.5 × ATR(14) × 0.1 BTC plus fees.

All five numbers (`kPeriod`, `kMult`, `rocPeriod`, `stopAtr`, `size`) are document parameters and can be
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
(cd raw && sha256sum -c ../examples/community/newgame812007-bit-keltner-roc-breakout/data-checksums.txt && for z in *.zip; do unzip -oq $z; done)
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
$BX documents validate --document examples/community/newgame812007-bit-keltner-roc-breakout/strategy.json --catalog ./catalog
$BX backtest --config examples/community/newgame812007-bit-keltner-roc-breakout/backtest.json --output ./reports
```

The validator reports `Keltner breakout with momentum confirmation: valid (0 warnings)`. The run writes
`reports/keltner-roc-breakout/result.json`; rerunning it reproduces `result.json` here figure for figure
(the backtest is deterministic). Paths in `backtest.json` are relative to the repository root.

## Result

100,000 USDT start, Binance taker fee 0.1 % on every fill, simulated book depth and partial fills.

| Figure | Value |
|---|---|
| Period | 2023-01-01 00:00 → 2026-11-30 20:00 UTC |
| Positions | 98 (35 winners, 63 losers, win rate 35.7 %) |
| Orders | 273 |
| Ending balance | 100,966.57 USDT |
| Total P&L | +966.57 USDT (+0.97 %) |
| Commissions | 1,380.64 USDT |
| Max drawdown | 3,617.38 USDT (3.48 %) |
| Profit factor | 1.09 |
| Average winner / loser | +321.35 / −163.18 USDT |
| Largest winner / loser | +1,366.94 / −574.05 USDT |
| Average holding time | about 3.2 days |

### Neighbouring settings

Each row changes one parameter and keeps the others at their defaults (same data, same fees):

| Change | Positions | Win rate | Total P&L (USDT) |
|---|---:|---:|---:|
| defaults (EMA 20 / 2 ATR / ROC 20 / stop 2.5 ATR) | 98 | 35.7 % | +966.57 |
| `kPeriod` 14 | 88 | 37.5 % | +2,208.22 |
| `kPeriod` 30 | 97 | 32.0 % | +948.58 |
| `kMult` 1.5 | 141 | 36.2 % | +960.86 |
| `kMult` 2.5 | 63 | 38.1 % | +2,953.45 |
| `rocPeriod` 10 | 98 | 35.7 % | +966.57 |
| `rocPeriod` 40 | 93 | 35.5 % | +1,415.51 |
| `stopAtr` 1.5 | 102 | 32.4 % | +2,223.15 |
| `stopAtr` 3.5 | 97 | 36.1 % | +636.62 |

Read honestly: the defaults are close to break-even after costs (profit factor 1.09, and the 1,381 USDT of
commissions is larger than the profit), so the edge is thin. What the grid does show is that the idea is
not a single lucky setting: all eight neighbours stay profitable, and a wider channel (`kMult` 2.5) or a
tighter stop does noticeably better because it trades less and cuts losers sooner. The momentum filter
adds little: with `rocPeriod` 10 the result is identical, because a close above the upper band almost
always comes with a positive short-term rate of change. The figures are a reproducible baseline, not a
recommendation.
