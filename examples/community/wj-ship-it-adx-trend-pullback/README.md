# ADX trend pullback

A long-only JSON strategy document (Engine document format v2) that buys
pullback reclaims only when a trend is actually present, instead of reacting
to every band touch in chop.

## Idea

- **Entry:** the close crosses back above the Bollinger middle band
  (20-period, k=2) on a bar close, **and** ADX(14) is above 25, **and**
  +DI is above −DI. The middle-band reclaim is the pullback trigger; the
  ADX/+DI conditions are the regime filter that keeps the strategy out of
  sideways markets where band reclaims whipsaw.
- **Sizing:** risk-percent sizing, 0.1% of balance per trade, measured
  against a stop below the Bollinger lower band.
- **Exit:** stop below the lower band offset by 2×ATR(14), target 3R,
  trail to breakeven after 1R, time stop after 240 bars.
- **Market / timeframe:** BTCUSDT, 1-minute bars (`SIM` venue in the
  submitted backtest; retarget `instruments[0].marketKey` and the catalog
  series to run it elsewhere).

Parameters (`bbPeriod`, `adxPeriod`, `adxMin`, `atrMult`, `riskPct`) are
document parameters and can be overridden in the backtest configuration.

## Reproduce

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Data: the repository's synthetic sample catalog, generated deterministically
by the examples project — no external data, nothing to download:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/wj-ship-it-adx-trend-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/wj-ship-it-adx-trend-pullback/backtest.json --output ./reports
```

`backtest.json` expects the catalog at `../catalog` relative to this
directory and writes reports to `../reports`; adjust those two paths if you
place the catalog elsewhere. Starting balances: 1,000,000 USDT and 10 BTC,
cash account, default simulated fill/fee model. No parameter overrides, no
seed beyond the sample catalog generator itself.

## Result (synthetic data — read this before the numbers)

`result.json` is the Engine output of the run above: 20,000 bars,
2025-01-01 to 2025-01-14 (synthetic timestamps), 50 closed positions,
40 winners / 10 losers, ending USDT balance 1,143,622.93 from 1,000,000,
max drawdown 10,061.84 USDT (0.89%), total commissions 55,409.81 USDT.

These figures demonstrate that the document validates, runs end to end and
is reproducible — **they are not evidence of profitability**. The sample
catalog is a synthetic random walk, not market data; the same configuration
on real data will behave differently, and the high commission total shows
how much of the gross result the default fee model consumes. For reference,
the built-in EMA-cross document example on the identical catalog closed
322 positions and lost 6,077.57 USDT (−0.61%) with 22,096.76 USDT of fees:
the ADX regime filter's visible effect here is far fewer, longer trades
(50 positions, ~3h52m average) rather than a return claim.

AI assistance was used to draft the document; it was validated with
`documents validate` (0 warnings) and backtested locally, and the figures
above are from that actual run.
