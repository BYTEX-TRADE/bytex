# RSI pullback in an uptrend

A trend-filtered mean-reversion strategy document. It buys short-term
oversold pullbacks only while the market is in an uptrend, and exits when
momentum recovers or the trend breaks. It is deliberately not a crossover
system: entries come from RSI dipping under a level inside an established
trend, not from one average crossing another.

## Idea and rules

- **Market / input:** SIM BTCUSDT, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Trend filter:** close above the 400-bar simple moving average.
- **Entry:** trend filter on **and** RSI(21) below 35. Market buy, fixed
  0.25 BTC, only when flat.
- **Exit:** RSI(21) rises above 65 (momentum recovered) **or** the close
  falls back below the 400-bar average (trend broken), whichever first.
  The whole position is closed at market.
- **Position sizing / risk:** one position at a time, fixed size, no
  leverage, no averaging down. The trend-break exit is the stop; there is
  no separate stop order, so a fast move through the average exits at the
  next bar close evaluation, not intrabar.
- **Parameters:** `trendPeriod` 400, `rsiPeriod` 21, `entryRsi` 35,
  `exitRsi` 65, `size` 0.25 BTC. All are document parameters and can be
  swept or overridden from the backtest configuration.

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/beendou-rsi-pullback-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/beendou-rsi-pullback-trend/backtest.json --output ./reports
```

The data is the examples project's synthetic catalog (20,000 generated
1-minute bars), so the run is fully reproducible from the command above;
no external dataset is needed. Starting balances are 1,000,000 USDT and
10 BTC on the SIM cash venue with `ohlcPath` bar execution, as in
`backtest.json`.

## Results

`result.json` in this directory is the Engine's JSON result from the
configuration above, run locally on 2026-12-29 with the .NET 10 SDK.
Checkable figures: 64 orders, 32 closed positions (17 winners, 15
losers, 53.1% win rate), final USDT balance 999,616.74 from
1,000,000.00 (pnl -383.26 USDT, -0.04%, fees 1,138.59 USDT),
maximum drawdown 560.30 USDT (0.06%). Period
2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 iterations.
The synthetic series is a plumbing check, not evidence the rules
make money on a real market; on this series the strategy roughly
breaks even before fees and loses the fee drag.

AI disclosure: this strategy document and README were drafted with an AI
agent (Muse) and reviewed by the submitter; the backtest was run locally
before submission.
