# Regression channel pullback in a fitted uptrend (BTCUSDT, 4 hours)

**Idea.** A pullback is only worth buying when the trend it pulls back from is
real. This strategy fits a least-squares line to the last 100 closes and asks
two questions about the fit itself before it buys anything: does the line slope
up, and does it explain at least half the variance (R-squared >= 0.5)? Only
then, when price closes below the channel's lower band (fit minus 1 sigma) with
RSI(14) at or below 45, does it buy the dip inside a trend that the data says
exists. In a sideways or noisy market the R-squared gate keeps it out entirely,
which is the point: most pullback systems lose their money buying dips in
markets that were never trending.

**Market.** Binance spot BTCUSDT, long only, 4-hour candles, evaluated at each
candle close.

**Entry.** All must hold at a close, and the strategy must be flat:

- close below the lower band of the 100-bar regression channel (k = 1 sigma);
- the fitted slope is positive;
- R-squared of the fit is at least 0.5;
- RSI(14) is at most 45;
- the post-loss cooldown (6 bars) is not active.

Then a market buy sized at 25% of the balance (cash account, no leverage).

**Exit.** Whichever comes first:

- protective stop 1 x ATR(14) below the entry fill;
- profit target at 1.5R (1.5 times the entry-to-stop distance);
- trailing stop to breakeven once the trade is 1R in profit;
- time stop after 60 bars (10 days).

**Sizing and risk.** One position at a time, no pyramiding, no leverage. With
25% of the balance in the position and a 1-ATR stop, a full stop-out costs
roughly 0.5-0.8% of the balance plus fees at recent BTC volatility. After a
losing close, entries pause for 6 bars.

All nine numbers (`lookback`, `channelK`, `r2Min`, `rsiCap`, `stopAtr`,
`targetR`, `sizePercent`, `timeStopBars`, `cooldownBars`) are document
parameters and can be overridden from a backtest configuration.

## Parameter choice, honestly

The shipped defaults came from a small in-sample sweep over the same data
reported below; they are not out-of-sample validated. Neighbouring settings
over the same window, run through the same engine and configuration with
parameter overrides: lookback 120 / k 1.25 / stop 1.25 ATR ended at
99,713.81 USDT; lookback 150 / k 1.5 ended at 100,300.81 USDT; raising
`r2Min` to 0.6 at the shipped lookback ended at 101,021.30 USDT; loosening
`rsiCap` to 55 ended at 95,447.85 USDT. The neighbourhood is mostly positive
but not uniformly, so treat the headline figure as one point in a parameter
neighbourhood, not as an expected return. Buy-and-hold over the same window
returned far more; this entry's value is the risk shape (2.87% maximum
drawdown, about 46% win rate over 71 trades), not raw return.

## Data

Binance spot BTCUSDT 4-hour klines, January 2023 to November 2026 (8,580 bars),
from Binance's public archive at `data.binance.vision`. The files are not
redistributed here; the commands below fetch exactly the same ones, and
`data-checksums.txt` beside this README holds the SHA-256 of every monthly
zip used.

```sh
mkdir -p raw
for y in 2023 2024 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  [ "$y$m" -gt 202611 ] && continue
  f=BTCUSDT-4h-$y-$m.zip
  curl -sfL -o raw/$f https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/$f
done; done
(cd raw && sha256sum -c ../examples/community/jajanb923-netizen-regression-pullback/data-checksums.txt && for z in *.zip; do unzip -oq $z; done)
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

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405,
Linux x86_64.

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/jajanb923-netizen-regression-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jajanb923-netizen-regression-pullback/backtest.json --output ./reports
```

The backtest writes `reports/regression-pullback/result.json`; the copy beside
this README is that file.

## Result (check these figures)

Cash account, 100,000 USDT starting balance, Binance spot fees from the
fetched instrument definition (0.1% taker), market fills at bar prices with
the engine's default fill model. All figures in USDT.

| Figure | Value |
| --- | --- |
| Period | 2023-01-01 to 2026-11-30 (8,580 bars) |
| Orders / positions | 213 orders, 71 positions (71 closed, 0 open) |
| Win rate | 46.5% (33 winners, 38 losers) |
| Ending balance | 102,803.28 USDT |
| Realized PnL | +2,803.28 USDT (+2.80%) |
| Commissions | 3,625.69 USDT |
| Max drawdown | 2,968.87 USDT (2.87%) |
| Profit factor | 1.20 |
| Sharpe / Sortino | 0.32 / 0.49 |
| Expectancy | +39.48 USDT per position |

Seventy-one trades over almost four years is a modest sample, and commissions
(3,625.69 USDT) exceed the net profit, so the result should be read as "the
mechanism runs, the R-squared gate keeps it out of noise, and it did not lose
money on this window", not as evidence of an edge.

AI disclosure: AI tools were used to write this strategy document and README;
the validation and backtest above were run for real and the figures are the
engine's own output.
