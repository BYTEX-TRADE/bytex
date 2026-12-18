# Aroon fresh trend with HMA slope and CCI cap

Community strategy entry for the DoraHacks Bytex hackathon.

Participant: ramantolol1012-dot

Engine commit this was written against: a0e400c3438e29dd0839bca6b081491c097606b2

Paper trading and backtest only.

No live orders, no leverage, no exchange account is needed to check this.

## The idea

Most trend entries ask whether price is high.

This one asks whether the highs are fresh.

Aroon(25) compares how recently the highest high and the lowest low of the
last 25 hourly bars happened.

When the Aroon oscillator is above 50, fresh highs dominate fresh lows.

That alone can fire in a noisy sideways market, so two more conditions
must hold at the same bar close.

Price must be above the Hull moving average HMA(50), and that HMA must
still be rising over the last 5 bars.

And CCI(20) must be below 100, so the entry is skipped when the move is
already stretched far from its mean.

## Market and timeframe

Instrument: BINANCE BTCUSDT spot.

Candles: 60 minute bars, last price, provider series.

Direction: long only.

One position at a time.

## Entry

All four conditions at a bar close:

1. Aroon oscillator (25) greater than 50.

2. Close greater than HMA(50).

3. HMA slope over 5 bars greater than 0 percent.

4. CCI(20) less than 100.

The order is a market buy, only when flat.

## Exit and risk

Position size: 25 percent of the free balance, capped at 25 percent.

Stop: 2 x ATR(14) below the entry price.

Target: 2R, where R is the entry to stop distance.

Trail: after price reaches 1R in profit, the stop moves to breakeven.

Time stop: 72 bars, so a stale trade is closed after three days.

## Files

strategy.json is the version 2 strategy document.

backtest.json is the runnable engine backtest configuration.

result.json is the engine result from that configuration.


## Engine result (real run)

Run in GitHub Actions on the fork: https://github.com/ramantolol1012-dot/bytex/actions/runs/50219279751

- Data: Binance BTCUSDT 1h, 2025-01-01 to 2025-12-31, 8760 bars, imported from Binance public monthly klines into a local catalog.
- Starting balance: 100000 USDT. Ending balance: 89103.12718423 USDT.
- Total PnL: -10896.87281577 USDT (-10.8969%).
- Closed positions: 126 long, 32 winners, 94 losers, win rate 25.3968%.
- Average winner: 454.51 USDT. Average loser: -270.65 USDT.
- Largest winner: 1234.28 USDT. Largest loser: -688.19 USDT.
- Orders: 385. Fills: 252. Iterations: 8760.
- Full machine-readable output: result.json in this folder.

This is a negative result on 2025 data and is reported as-is; it is not a claim of profitability.
(Added from the real engine run before this pull request is opened.
It is never hand written.)

python-backtest.py and python-result.json are an independent Python mirror
of the same rules on synthetic seeded data.

They are a logic check only.

They are not market data and they are not an engine result.

## Reproduce the engine run

From the repository root, first validate the document:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ramantolol1012-dot-aroon-hma-fresh-trend/strategy.json --catalog ./catalog
```

Prepare the catalog with public BTCUSDT hourly bars.

One public source is the Binance public data archive.
Download the monthly BTCUSDT 1h kline files for the window you want,
convert them to the CSV columns timestamp,open,high,low,close,volume,
then import:

```sh
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
```

Record the exact window, the file names and their SHA-256 checksums
in this README when the real run is done, so a reviewer can fetch the
same files. The data itself is not redistributed here.

Then run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ramantolol1012-dot-aroon-hma-fresh-trend/backtest.json --output ./reports
```

The engine writes reports/<run-id>/result.json.

Copy that file, unchanged, to this folder as result.json.

Check these figures against the README of the real run:
closed positions, final balance in USDT, commissions in USDT,
and maximum drawdown in USDT.

## Python logic check (synthetic, honest limits)

Command:

```sh
python3 python-backtest.py
```

Data: synthetic regime switching random walk, seed 42, 17520 hourly bars,
start price 60000, fee 0.1 percent per side, entry at next bar open,
stop checked before target inside a bar.

Result on that synthetic data, starting from 100000 USDT:

Ending balance 115264.52 USDT, profit 15264.52 USDT (+15.26 percent).

300 closed positions, 98 winners, 202 losers, win rate 32.7 percent.

Fees 15563.24 USDT. Maximum drawdown 12408.56 USDT. Profit factor 1.22.

Please read that number with care.

Synthetic data with long trend regimes is friendly to a trend strategy,
so this is not evidence the strategy makes money on real BTCUSDT.

The parameter neighbours on the same synthetic data are mixed:

Aroon floor 40: +15788.34 USDT. Aroon floor 60: +9513.77 USDT.

HMA 40: -509.52 USDT. HMA 60: +8525.04 USDT.

CCI cap 80: +2013.87 USDT. CCI cap 120: +13903.88 USDT.

ATR stop 1.5: -335.61 USDT. ATR stop 2.5: +19057.93 USDT.

Two of eight neighbours lose money, fees are large, and the win rate
is low. The 2R target carries the result.

That fragility is stated plainly so a reviewer does not have to find it.

## AI disclosure

AI tools helped write the strategy document, the Python mirror and
this README.

Every number above comes from a run that was actually executed,
and the synthetic data is labelled as synthetic wherever it appears.
