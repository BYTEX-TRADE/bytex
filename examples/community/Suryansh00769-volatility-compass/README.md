# Volatility Compass

BTC/USDT spot · four-hour candles · long only · Bytex JSON v2

Can a breakout clear two days of resistance after an entire day of lower highs
and higher lows? This strategy measures compression using the extremes of two
**disjoint** 24-hour windows. It requires the close to clear the older ceiling
while the tighter floor stays intact. It uses no volume signal.

## What changed

The entry and exit signals stayed fixed. The revised rule risks 0.25% of cash
per setup with a 20% allocation cap. The original used 0.30% and 15%.
A wide stop now buys less BTC. A tight stop can buy more, increasing exposure
to price gaps. All 137 trades had identical times and fill prices in the two
runs. I chose the revision for lower drawdown in every window, accepting
smaller gains in two windows.

## Results after fees

Each replay starts flat with 10,000 USDT. Returns are cumulative within each
row. Drawdown is the engine's maximum percentage drawdown. No positions
remained open. Links lead to the unmodified revised reports.

| Candle opens (UTC) | Bars | Trades | Return, original → revised | Drawdown, original → revised | Final USDT |
|---|---:|---:|---:|---:|---:|
| [Sep–Dec 2017](check-result.json) | 731 | 7 | +4.61% → +3.83% | 0.98% → 0.82% | 10,382.93 |
| [2018–19](audit-result.json) | 4,365 | 30 | +0.93% → +1.37% | 2.73% → 2.52% | 10,136.58 |
| [Mar 2020–Dec 2021](early-result.json) | 4,026 | 31 | +7.32% → +6.08% | 1.81% → 1.51% | 10,607.51 |
| [2022–25](result.json) | 8,766 | 57 | +12.44% → +13.18% | 1.81% → 1.65% | 11,317.69 |
| [Jan–Nov 2026](holdout-result.json) | 2,004 | 12 | −1.46% → −1.34% | 2.09% → 1.87% | 9,865.63 |

For the original sizing, edit a separate copy of strategy.json. In the size
node set sizing.value to "0.3" and sizing.maxPercentOfBalance to "15".
Point a copy of each config at that document and use a separate output directory.

**Selection and limitations.** I screened trend, volume, exit and sizing changes.
A volume filter improved the three recent windows but raised 2018–19 drawdown
to 3.40%, so I dropped it. All periods from 2018 on informed development,
including the former 2026 holdout. The 2017 check was reserved until after
sizing selection and covers just seven trades. The 2022–25 run paid 104.80 USDT
in fees and won 28 of 57 trades. Its largest trade earned 505.89 USDT, leaving
811.80 USDT if removed at recorded sizes. Trades closing in 2025 lost 11.33
USDT and the 2026 replay also lost money. Future profitability is uncertain.

**Execution stress.** Verify.cs reprices each recorded buy 0.05% higher and
each sale 0.05% lower, charging 0.20% per fill. It keeps quantities and timing
fixed, so this measures cost sensitivity without simulating new orders.
Stressed net P&L in chronological order was +375.74, +87.07, +554.87,
+1,160.50 and −166.33 USDT.

## Signal and risk

1. At each bar close, compare bars −12 through −7 with bars −6 through −1.
   The newer high must be strictly lower and the newer low strictly higher.
   The graph takes six-bar changes in rolling highs and lows. The verifier
   calculates the two separate ranges directly.
2. Require a close above the preceding 12-bar high and a low above the newer
   floor. Reject ties, outside reversals and signals before ATR(14) is ready.
3. When flat and outside a six-bar cooldown after a close, buy at market.
   Size in BTC as the smaller of 0.25% of cash divided by (signal high minus
   newer floor) and 20% of cash divided by signal high. Round down to six
   decimals. Fees and gaps can increase the loss beyond the price-risk budget.
4. Stop at the newer floor. After a close gains one initial risk distance,
   trail three Wilder ATRs below the close, tightening only. Exit after 84 bars
   (14 days) if still open. No fixed target or leverage.

**First entry, 11 January 2022, 20:00 UTC.** The older range was
39,650.00–42,786.70 and the newer range was 40,564.89–42,627.66 USDT.
The low held at 41,680.44 and the close reached 42,972.05. With a signal high
of 43,100.00, the risk budget gave 25 / 2,535.11 = 0.009861 BTC rounded down.
The engine filled at 43,036.02 USDT. See the first fill in [result.json](result.json).

## Reproduce

Use .NET 10 and Bytex commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
Run from the repository root with the submitted directory present.
[Prepare.cs](Prepare.cs) downloads public [Binance spot monthly archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/4h/)
into `reports/volatility-compass-zips`. It checks four-hour spacing,
bar counts and a pinned SHA-256 of UTC close milliseconds and the five original
OHLCV fields. A candle is released at its right edge. The 2017 and 2018–19 archives lack one and 15 bars respectively. The pinned
digests preserve these gaps. Windows count observed bars, so elapsed time can
exceed the nominal duration around gaps. The 2020 test starts
in March because February 2020 lacks the 19 February 12:00 UTC open.
Prepare each catalog once. Existing catalogs can be reused by skipping preparation.

```sh
d=examples/community/Suryansh00769-volatility-compass
dotnet run --file "$d/Prepare.cs"
dotnet run --project src/Bytex.Cli -- documents validate --document "$d/strategy.json" --catalog ./catalog-volatility-compass
dotnet run --project src/Bytex.Cli -- backtest --config "$d/backtest.json" --output ./reports
dotnet run --file "$d/Verify.cs"

for period in check audit early holdout; do
  dotnet run --file "$d/Prepare.cs" -- "--$period"
  dotnet run --project src/Bytex.Cli -- backtest --config "$d/$period.json" --output ./reports
  dotnet run --file "$d/Verify.cs" -- "--$period"
done
```

SIM cash uses the Bytex BTCUSDT test instrument with 0.10% fees per fill,
OHLC path execution, seed 42, zero latency and no random slippage. The model
uses the midpoint of high and close for a market buy and low and close for a
timed sale. A gap below a resting stop exits at the open. Actual fills may differ.

[Verify.cs](Verify.cs) independently rebuilds signals, sizing, trailing stops,
fills and fees from the catalog. It checks the cash balance and compares the
replay with the checked-in report excluding only runStarted, runFinished and
elapsedSeconds. Expect 14, 60, 62, 114 and 24 fills in chronological order.
