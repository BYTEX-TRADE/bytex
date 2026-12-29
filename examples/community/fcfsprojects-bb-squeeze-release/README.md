# fcfsprojects-bb-squeeze-release

Community strategy for the BYTEX Engine 1.0.1 hackathon, strategy track.

## Idea

Bollinger squeeze release on SIM BTCUSDT, 1-minute bars.

Price often coils while Bollinger band width is unusually narrow, then expands. This strategy buys the first bar close that crosses above the upper Bollinger band, but only when both of these are true on that same bar:

1. The z-score of Bollinger band width over the last 50 bars is below `-0.5`, so the bands are compressed relative to their own recent history.
2. The slope of the Bollinger middle band over 5 bars is positive, so the release is in the direction of a rising mean rather than a drop through the upper band after a selloff... the cross itself is upward, and the slope filter rejects a rising upper band that is not backed by a rising middle.

This is not a parameter change of the shipped EMA cross, breakout-retest, or support-bounce examples. Those use moving-average crosses, a range breakout with an RSI cap, or a support hold. This entry uses band-width compression plus an upper-band cross.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` spot
- Bars: 1-minute last-price bars
- Data: generated locally by the repository example generator, not a venue download

## Entry and exit

Entry, all on the bar close:

- close crosses above the upper Bollinger band (period 20, 2 deviations)
- Bollinger width z-score (50) < -0.5
- middle-band slope (5) > 0
- only when flat

Exit, managed by `risk.exit`:

- stop: 1.5 ATR(14) below the entry price
- target: 2R
- trail: move the stop to breakeven after 1R
- time stop: close after 120 bars if neither stop nor target has closed the position

## Position sizing and risk

- `riskPercent` sizing at 0.5% of the quote balance
- estimated position capped at 20% of the balance (`maxPercentOfBalance`)
- the stop used for sizing is `close - atrMult * ATR`, wired into the order's stop input, and `atrMult` is the same parameter used by the protective stop
- one position at a time

The synthetic series is a random walk. A losing result here is not a claim about live BTC, and raw profit is not the point of the entry. The risk rules are the part to review: fixed fractional risk, a balance cap, a protective stop, a 2R target, a breakeven trail, and a time stop.

## Reproduce

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Engine 1.0.1, V2 documents).

From the repository root, with the .NET 10 SDK:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 3000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/fcfsprojects-bb-squeeze-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/fcfsprojects-bb-squeeze-release/backtest.json --output ./reports
```

`write-sample-catalog ./catalog 3000` writes the SIM BTCUSDT instrument and 3,000 deterministic minute bars from `TestData.RandomWalkBars`: seed 7, start price 50,000, starting at 2025-01-01T00:00:00Z. The backtest config uses starting balances `1000000 USDT` and `10 BTC`. Fees are the instrument defaults, maker and taker 0.001. No parameter overrides and no extra seed are set in `backtest.json`.

`documents validate` reported: `Bollinger squeeze release: valid (0 warnings)`.

A second run of the same backtest matched the first `result.json` after dropping `runStarted`, `runFinished` and `elapsedSeconds`.

## Result

From `result.json` of that run. Currency is USDT unless noted.

| Figure | Value |
| --- | ---: |
| Orders | 90 |
| Fills (rows in fills.csv) | 435 |
| Positions | 30 |
| Closed positions | 30 |
| Winners / losers | 8 / 22 |
| Win rate | 26.7% |
| Starting USDT | 1,000,000.00 |
| Ending USDT | 991,286.55420853 |
| Realized P&L | -8,713.44579147 USDT |
| Commissions | 11,950.23960414 USDT |
| Max drawdown | 8,822.07314118 USDT (0.88%) |
| BTC balance | unchanged at 10 |

Period: 2025-01-01T00:01:00Z to 2025-01-03T02:00:00Z.

## Files

- `strategy.json` — V2 strategy document
- `backtest.json` — runnable backtest configuration
- `result.json` — engine result from the run above
