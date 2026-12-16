# Donchian breakout with trend and money-flow filters (BTCUSDT, 4 hours)

**Idea.** A classic channel breakout: when price closes above the highest high of the last 55 bars, a
new leg up has probably started, so buy it and ride it until the market makes a 20-bar low. Plain
breakouts fire too often in falling and sideways markets, so two filters decide whether a breakout is
worth taking: price must already be above its 200-bar EMA, and the money flow index must show that
volume-weighted buying is in charge.

**Market.** Binance spot BTCUSDT, long only, 4-hour candles, evaluated at each candle close.

**Entry.** All three must hold at a close, and the strategy must be flat:

- the close is above the Donchian(55) upper band of the *previous* 55 bars (`excludeCurrent: true`,
  so the current bar can actually break the channel);
- the close is above EMA(200);
- MFI(14) is above 55.

Then a market buy of a fixed 0.1 BTC.

**Exit.** Whichever comes first:

- the close falls below the Donchian(20) lower band of the previous 20 bars: market sell of the whole
  position;
- the protective stop: 2 × ATR(20) under the fill, placed at the venue when the position opens.

**Sizing and risk.** Fixed 0.1 BTC per trade, one position at a time, no pyramiding, no leverage (cash
account). A full stop-out costs 2 × ATR(20) × 0.1 BTC plus fees.

All six numbers (`entryPeriod`, `exitPeriod`, `trendPeriod`, `mfiMin`, `stopAtr`, `size`) are
document parameters and can be overridden from a backtest configuration.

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
(cd raw && sha256sum -c ../examples/community/newgame812007-bit-donchian-breakout-mfi/data-checksums.txt && for z in *.zip; do unzip -oq $z; done)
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
$BX documents validate --document examples/community/newgame812007-bit-donchian-breakout-mfi/strategy.json --catalog ./catalog
$BX backtest --config examples/community/newgame812007-bit-donchian-breakout-mfi/backtest.json --output ./reports
```

The validator reports `Donchian breakout with trend and money-flow filters: valid (0 warnings)`. The run
writes `reports/donchian-breakout-mfi/result.json`; rerunning it reproduces `result.json` here figure for
figure (the backtest is deterministic). Paths in `backtest.json` are relative to the repository root.

## Result

100,000 USDT start, Binance taker fee 0.1 % on every fill, simulated book depth and partial fills.

| Figure | Value |
|---|---|
| Period | 2023-01-01 00:00 → 2026-11-30 20:00 UTC |
| Positions | 59 (20 winners, 39 losers, win rate 33.9 %) |
| Orders | 142 |
| Ending balance | 103,078.65 USDT |
| Total P&L | +3,078.65 USDT (+3.08 %) |
| Commissions | 854.40 USDT |
| Max drawdown | 3,011.33 USDT (2.86 %) |
| Profit factor | 1.43 |
| Average winner / loser | +514.60 / −184.96 USDT |
| Largest winner / loser | +2,572.46 / −347.66 USDT |
| Average holding time | about 6.4 days |

### Neighbouring settings

Each row changes one parameter and keeps the others at their defaults (same data, same fees):

| Change | Positions | Win rate | Total P&L (USDT) |
|---|---:|---:|---:|
| defaults (55 / 20 / EMA 200 / MFI 55 / 2 ATR) | 59 | 33.9 % | +3,078.65 |
| `entryPeriod` 40 | 63 | 34.9 % | +4,192.45 |
| `entryPeriod` 70 | 57 | 31.6 % | +2,595.64 |
| `exitPeriod` 10 | 70 | 30.0 % | +1,404.13 |
| `exitPeriod` 30 | 52 | 32.7 % | +4,158.88 |
| `mfiMin` 0 (filter off) | 61 | 32.8 % | +2,695.91 |
| `mfiMin` 50 | 61 | 32.8 % | +2,695.91 |
| `mfiMin` 60 | 58 | 34.5 % | +3,028.96 |
| `stopAtr` 1.5 | 60 | 33.3 % | +4,594.85 |
| `stopAtr` 3 | 55 | 36.4 % | +2,516.05 |

Read honestly: this is a trend-following profile. Two trades in three lose, but losers are cut at about
−185 USDT on average while winners run to about +515, so the strategy makes money from a few long
trends (the best single trade is +2,572 USDT). All nine neighbouring settings stay profitable, which
suggests the result is not a lucky parameter choice; a shorter exit channel hurts most because it cuts
winners early. The money-flow filter does little here: switching it off or setting it to 50 changes the
result by under 400 USDT, and the EMA(200) trend filter does most of the work. A 3 % gain over almost
four years on a 0.1 BTC position is small against simply holding BTC; the figures are a reproducible
baseline, not a recommendation.
