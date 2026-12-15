# Negative funding long (BTCUSDT perpetual, 4h)

## Idea

A perpetual's funding rate is what one side pays the other every eight hours to hold its position. When it turns
negative, shorts are crowded enough to pay longs. This strategy buys the BTCUSDT perpetual only then, is paid funding
while it waits, and gets out when funding is back near its normal positive level, on a 5 % stop or after a week.

The signal is the funding rate itself (`data.funding`), not a price indicator. Funding is charged to the account
in the backtest at every settlement, in both directions, so the result includes what holding the perpetual cost or
paid.

## Market and data

- Binance USD-M `BTCUSDT` perpetual (`bx-market:v2/BINANCE/BTCUSDT-PERP`), 4h candles
  (`bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider`) and the 8-hourly funding rates Binance published,
  January 2020 to November 2026.
- Source: Binance's public archive, `https://data.binance.vision/data/futures/um/monthly/klines/BTCUSDT/4h/` and
  `.../fundingRate/BTCUSDT/`, 83 monthly zips of each. No market data is committed. `prepare-data.sh` downloads them,
  checks every zip against `SHA256SUMS` (the same digests Binance publishes beside each file; SHA-256 of
  `SHA256SUMS` itself: `2a9db1e00e35744ba862871018a6e8d967153f44b19a03d651dad672ddfd0fe9`) and builds `./catalog`:
  15,156 bars and 7,578 funding rates. The bar CSV it derives has SHA-256
  `71535aa3b231858ba55dc55aca4d6f01c16582635c3a374ffc9343dc9a75eaa5`.
- `bytex catalog import-csv` reads bars, quotes and trades but not funding, so `tools/ImportFunding` (about 80 lines
  of C# over `MarketArchive`) writes the instrument definition and the funding rates. The instrument is Binance's:
  0.1 tick, 0.001 BTC step, 100 USDT minimum order, 0.02 % maker / 0.05 % taker (standard tier), 5 % initial margin.
- Bars are stamped at their close (open + 4h - 1 ms), so a bar is never seen before it finished and a funding rate
  settled at 00:00, 08:00 or 16:00 UTC reaches the strategy at the first bar close after it.
- Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.

## Rules

| | |
| --- | --- |
| Entry | Funding rate below `entryRate` (-0.005 % per 8h) at a bar close, flat, and not within `cooldownBars` (42 bars, 7 days) of a losing trade: buy at market. |
| Size | 90 % of the free USDT balance, 1x leverage, margin account, netting. No pyramiding. |
| Exit | Funding back at or above `exitRate` (0.005 %): close at market. |
| Stop | 5 % below the fill (`stopPct`), resting at the venue. |
| Time stop | 42 bars, 7 days (`maxBars`). |
| Costs | Taker fee 0.05 % on every market order and stop; funding paid or received at each settlement on the position's value at the last price. |
| Account | 10,000 USDT, venue `BINANCE`, `ohlcPath` bar execution, default fill model. |

## How the parameters were chosen

In-sample is 2020-01-01 to 2022-12-31, out-of-sample is 2023-01-01 to 2026-11-30. `sweep-in-sample.json` runs a grid
of 36 points on the in-sample period only: `entryRate` 0 / -0.005 / -0.01, `exitRate` 0.005 / 0.01, `stopPct`
5 / 10 / 15, `maxBars` 42 / 84. The rule, applied to the in-sample table: take the (entryRate, exitRate) pair whose
six stop and time-stop variants have the best median return, then the best run inside it. That is entryRate -0.005,
exitRate 0.005, stopPct 5, maxBars 42 (run 12). `backtest.json` then runs exactly that point once on the
out-of-sample period. Nothing out of sample was looked at before the choice.

Median return of the six variants per pair (funding included):

| entryRate / exitRate | in-sample | out-of-sample |
| --- | ---: | ---: |
| 0 / 0.005 | 7.66 % | 38.68 % |
| 0 / 0.01 | 11.77 % | 70.50 % |
| **-0.005 / 0.005 (chosen)** | **35.43 %** | **16.36 %** |
| -0.005 / 0.01 | 13.94 % | 55.50 % |
| -0.01 / 0.005 | 16.52 % | 14.65 % |
| -0.01 / 0.01 | 4.45 % | 19.35 % |

The out-of-sample column comes from `sweep-out-of-sample.json`, run after the choice and not used for it. The
in-sample winner was fourth of six out of sample: the ranking did not carry over. All 36 grid points made money out of
sample (3.78 % to 88.46 %, median 20.13 %), and every one of them made far less than holding.

## Results

All figures in USDT on a 10,000 USDT start, funding included.

| | In-sample 2020-2022 | Out-of-sample 2023-01 to 2026-11 |
| --- | ---: | ---: |
| Strategy return | +38.61 % | **+16.15 %** (11,615.44 USDT) |
| Strategy max drawdown | 16.03 % | 22.22 % |
| Closed trades (won / lost) | 60 (30 / 30) | 35 (18 / 17) |
| Fees paid | 695.32 | 354.50 |
| Funding received, net | +84.38 | +19.08 |
| Time in the market | 7.2 % | 8.1 % |
| Buy and hold, same perpetual, 90 % at 1x, funding charged | -95.00 % (paid 22,988.33 USDT funding, liquidated 2022-06-18 at 18,059.4) | +134.57 % (paid 9,961.82 USDT funding), max drawdown 64.07 % |
| BTCUSDT perpetual price, first open to last close | +130.03 % (7,189.43 to 16,537.60) | +260.31 % (16,537.50 to 59,586.70) |

Out of sample the strategy made 16 % in almost four years while the price went up 260 %; it was in the market 8 % of
the time with a third of the buy-and-hold drawdown. The funding it collects is small (19 USDT out of sample): the
return comes from price moves after funding turns negative, not from the payments. The buy-and-hold rows hold a fixed
quantity bought on the first bar, so the funding it pays grows with the price; in 2020-2022 that funding exceeded
the account and the position was liquidated in June 2022.

## Reproduce

From the repository root, with .NET 10 and `curl`, `unzip`, `sha256sum`, `python3`:

```sh
bash examples/community/ToukoUrsin-negative-funding-long/prepare-data.sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/ToukoUrsin-negative-funding-long/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/ToukoUrsin-negative-funding-long/backtest.json
python3 -c "import json,sys; a,b=(json.load(open(p)) for p in sys.argv[1:]); [d.pop(k) for d in (a,b) for k in ('runStarted','runFinished','elapsedSeconds')]; print('same' if a==b else 'DIFFERENT')" examples/community/ToukoUrsin-negative-funding-long/result.json reports/negative-funding-out-of-sample/result.json
python3 examples/community/ToukoUrsin-negative-funding-long/funding-adjusted.py reports/negative-funding-out-of-sample/result.json
```

`result.json` is the engine's output of `backtest.json`; a rerun matches it except for the three wall-clock fields
the comparison drops. The other configurations: `sweep-in-sample.json` (the 36-point in-sample grid),
`sweep-out-of-sample.json` (the same grid out of sample), `backtest-buy-and-hold.json` (buy and hold with
`buy-and-hold.json`, both periods).

Figures to check in `result.json`: `totalOrders` 101, `totalPositions` 35, `endingBalance` 11615.44156640 USDT,
`totalCommissions` 354.50 USDT, 35 closed positions with 18 winners, the `funding` rows summing to +19.08 USDT.

**The engine's own `returnPercent` (15.96 %), `totalPnl` and `maxDrawdownPercent` (22.19 %) leave funding out** at
this commit (upstream issue #64): `endingBalance` and the `funding` table include it, the equity curve does not.
`funding-adjusted.py` adds the result's own funding rows to its own equity curve and prints the figures used above.
For this strategy the difference is small; for the buy-and-hold run it is the difference between the +134.88 % the
engine prints for 2020-2022 and the -95 % the account actually ended at.

## Limits

- 35 out-of-sample trades, and the gain is not steady: +1,015.68 USDT on trades opened in 2023, +950.04 in 2024,
  +4.73 in 2025 and -374.10 in 2026 (12 trades). One more or one fewer squeeze moves the total by several percent.
- Funding and liquidation are valued at the last trade price; the simulator keeps no mark price.
- Bars only: a market order fills at the close of the bar that triggered it, the stop where the bar path crosses it;
  no spread, queue or impact.
  Fees are Binance's standard tier with no BNB discount.
- One instrument and one venue. Negative funding on Binance is a market-wide signal; other venues and coins were not
  tested.
- At this commit `ShippedExampleTests` parses every `*.json` under `examples/` and fails on a community
  `result.json` (upstream issues #4 and #404); that affects every community entry that follows the guide.

ToukoUrsin
