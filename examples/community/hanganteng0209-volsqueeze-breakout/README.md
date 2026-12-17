# Volatility squeeze breakout (BTCUSDT, 4 hours)

**Idea.** Breakouts that start from compressed volatility travel further than breakouts out of an already
noisy market. This strategy measures compression with the z-score of Bollinger band width: when the width
sits well below its own recent average, the market is coiled. It then waits for a close above the prior
Donchian channel high — price leaving the range it was coiled in — and follows it with a risk-managed exit.

**Market.** Binance spot BTCUSDT, long only, 4-hour candles, evaluated at each candle close.

**Entry.** All must hold at a close, and the strategy must be flat:

- the z-score (50 bars) of Bollinger band width (20 bars, 2σ) is below −1 (volatility compression);
- the close crosses above the 40-bar Donchian upper band computed from completed bars only;
- the post-loss cooldown (12 bars) is not active.

Then a market buy sized by risk: the quantity is chosen so that a stop-out at the Donchian middle line
costs 1% of the balance, capped at 25% of the balance in notional.

**Exit.** Whichever comes first:

- protective stop at the Donchian middle line minus 0.5 × ATR(14), placed when the position opens;
- profit target at 2R (twice the entry-to-stop distance);
- trailing stop: once the trade is 1R in profit, the stop trails 1.5 × ATR(14) behind the close;
- time stop: the position closes after 120 bars (20 days) regardless.

**Sizing and risk.** One position at a time, no pyramiding, no leverage (cash account). A full stop-out
costs about 1% of the balance plus fees. After a losing close, entries pause for 12 bars.

All ten numbers (`bbPeriod`, `zPeriod`, `squeezeZ`, `donchianPeriod`, `atrPeriod`, `riskPercent`,
`maxPercent`, `targetR`, `timeStopBars`, `cooldownBars`) are document parameters and can be overridden
from a backtest configuration.

## Parameter choice, honestly

The shipped defaults (`squeezeZ` −1, `donchianPeriod` 40) came from a small in-sample sweep over the same
data reported below; they are not out-of-sample validated. For reference, the looser pair
(`squeezeZ` −0.5, `donchianPeriod` 20) produced 80 trades at −9.25% over the same window, and
`donchianPeriod` 40 alone produced 33 trades at +0.49%. Treat the headline figure as one point in a
parameter neighbourhood, not as an expected return.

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
(cd raw && sha256sum -c ../examples/community/hanganteng0209-volsqueeze-breakout/data-checksums.txt && for z in *.zip; do unzip -oq $z; done)
# open_time is in milliseconds before 2025 and in microseconds from 2025 on; keep the first six columns
cat raw/BTCUSDT-4h-*.csv | awk -F, '{t=$1; if (t > 100000000000000) t=int(t/1000); print t","$2","$3","$4","$5","$6}' \
  | sort -t, -k1,1n > btcusdt-4h.csv

BX="dotnet run --project src/Bytex.Cli --"
$BX catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT --base-url https://data-api.binance.vision
$BX catalog import-csv --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
$BX catalog check --path ./catalog
```

## Reproduce the run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405, Linux x86_64.

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/hanganteng0209-volsqueeze-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/hanganteng0209-volsqueeze-breakout/backtest.json --output ./reports
```

The backtest writes `reports/volsqueeze-breakout/result.json`; the copy beside this README is that file.

## Result (check these figures)

Cash account, 100,000 USDT starting balance, Binance spot fees from the fetched instrument definition
(0.1% taker), market fills at bar prices with the engine's default fill model. All figures in USDT.

| Figure | Value |
| --- | --- |
| Period | 2023-01-01 → 2026-11-30 (8,580 bars) |
| Orders / positions | 44 orders, 14 positions (14 closed, 0 open) |
| Win rate | 50.0% (7 winners, 7 losers) |
| Ending balance | 101,745.97 USDT |
| Realized PnL | +1,745.97 USDT (+1.75%) |
| Commissions | 584.54 USDT |
| Max drawdown | 4,838.30 USDT (4.54%) |
| Profit factor | 1.23 |
| Sharpe / Sortino | 0.17 / 0.27 |
| Expectancy | +124.71 USDT per position |

Fourteen trades over almost four years is a small sample: the strategy trades rarely by design, and the
result should be read as "the mechanism runs and did not lose money on this window", not as evidence of an
edge. Buy-and-hold over the same window returned far more; this entry's value is the risk shape
(4.54% max drawdown, ~1% risk per trade), not raw return.

## AI disclosure

This submission was prepared with AI assistance (strategy design, document authoring, backtest runs and
this README), as disclosed in the pull request.
