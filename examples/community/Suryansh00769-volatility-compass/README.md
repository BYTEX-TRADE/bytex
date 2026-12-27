# Volatility Compass

BTC/USDT spot · four-hour candles · long only · Bytex JSON v2

Can a breakout clear two days of resistance after an entire day of lower highs
and higher lows? This strategy measures compression using the extremes of two
**disjoint** 24-hour windows. It requires the close to clear the older ceiling
while the tighter floor stays intact. It uses no volume signal.

## Results after fees

Each replay starts flat with 10,000 USDT. Returns are cumulative for that row.
All positions closed. The three runs reset their indicators and cash separately.

| UTC candle opens | Bars | Closed trades | Fees (USDT) | Final USDT | Return | Max drawdown |
|---|---:|---:|---:|---:|---:|---:|
| [Mar 2020–Dec 2021](early-result.json) | 4,026 | 31 | 42.30 | 10,731.86 | +7.32% | 1.81% |
| [2022–2025 development](result.json) | 8,766 | 57 | 115.70 | 11,243.72 | +12.44% | 1.81% |
| [Jan–Nov 2026 holdout](holdout-result.json) | 2,004 | 12 | 23.73 | 9,853.83 | −1.46% | 2.09% |

I compared window lengths and trend filters on 2022–2025 before freezing the
rules for the other two runs. The development result is selection-biased.
Of 57 trades, 28 won. The largest contributed 417.28 USDT. Subtracting that
trade leaves 826.43 USDT at the recorded sizes. Charging the same fees again
on every fill instead leaves 1,128.02 USDT. These are arithmetic sensitivities.
The strategy lost 87.69 USDT on trades closing in 2025 and lost money again
in the 2026 holdout. The recent sample is small and profitability is uncertain.

### What did each rule add?

I replayed two controls with identical sizing and exits. In a copy of
[strategy.json](strategy.json), change the source of the edge ending at
`entry:a` from `coil:out` to `envelope:ready` to bypass compression and remove
the disconnected coil and its four upstream slope/comparison nodes. For the
second control start from the original and change only `release:b` from
`envelope:high` to `inner:high`. Point the config at the copy.

| Entry | 2022–25 trades / return / drawdown | 2026 trades / return / drawdown |
|---|---:|---:|
| No compression requirement | 128 / +6.99% / 3.70% | 32 / −0.59% / 2.68% |
| Clear the inner high only | 106 / +7.76% / 3.56% | 27 / −2.05% / 2.96% |
| Full rules | 57 / +12.44% / 1.81% | 12 / −1.46% / 2.09% |

Both filters together reduced turnover and drawdown in both periods. Removing
compression lost less money in 2026.

## Signal and risk

1. At each bar close, compare bars −12 through −7 with bars −6 through −1.
   The newer high must be strictly lower and the newer low strictly higher.
   The graph takes six-bar changes in rolling highs and lows. The verifier
   calculates the two separate ranges directly.
2. Require a close above the preceding 12-bar high and a low above the newer
   floor. Reject ties, outside reversals and signals before ATR(14) is ready.
3. When flat and outside a six-bar cooldown after a close, buy at market.
   Size in BTC as the smaller of 0.30% of cash divided by (signal high minus
   newer floor) and 15% of cash divided by signal high. Round down to six
   decimals. Fees and gaps can increase the loss beyond the price-risk budget.
4. Stop at the newer floor. After a close gains one initial risk distance,
   trail three Wilder ATRs below the close, tightening only. Exit after 84 bars
   (14 days) if still open. No fixed target or leverage.

**First entry, 11 January 2022, 20:00 UTC.** The older range was
39,650.00–42,786.70 and the newer range was 40,564.89–42,627.66 USDT.
The low held at 41,680.44 and the close reached 42,972.05. With a signal high
of 43,100.00, the risk budget gave 30 / 2,535.11 = 0.011833 BTC rounded down.
The engine filled at 43,036.02 USDT. See the first fill in [result.json](result.json).

## Reproduce

Use .NET 10 and Bytex commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
Run from the repository root with the submitted directory present.
[Prepare.cs](Prepare.cs) downloads public [Binance spot monthly archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/4h/)
into `reports/volatility-compass-zips`. It checks continuous four-hour spacing,
bar counts and a pinned SHA-256 of UTC close milliseconds and the five original
OHLCV fields. A candle is released at its right edge. The earlier test starts
in March because February 2020 lacks the 19 February 12:00 UTC open.
Prepare each catalog once. Existing catalogs can be reused by skipping preparation.

```sh
d=examples/community/Suryansh00769-volatility-compass
dotnet run --file "$d/Prepare.cs"
dotnet run --project src/Bytex.Cli -- documents validate --document "$d/strategy.json" --catalog ./catalog-volatility-compass
dotnet run --project src/Bytex.Cli -- backtest --config "$d/backtest.json" --output ./reports
dotnet run --file "$d/Verify.cs"

for period in early holdout; do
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
elapsedSeconds. Expect 62, 114 and 24 fills in chronological order.
