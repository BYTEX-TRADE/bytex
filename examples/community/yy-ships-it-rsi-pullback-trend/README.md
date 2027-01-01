# RSI pullback in an uptrend

A long-only mean-reversion entry with a trend filter and an ATR bracket, written as an Engine v2 strategy document (`strategy.json`). It buys a short-term dip only while the larger trend is up, instead of buying every oversold reading in a falling market.

## Idea

- **Market / timeframe:** BTC/USDT spot, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` in the supplied backtest; retarget the instrument and candle series to run it elsewhere).
- **Trend filter:** the close must be above EMA(120). No long entries against the trend.
- **Entry:** RSI(14) below 35 while the trend filter is on. Market buy, fixed size 0.25 BTC, only when flat — one position at a time, no averaging down.
- **Exit / risk rules:** `risk.exit` places a stop 2×ATR(14) below the fill and a target at 2R (twice the entry-to-stop distance). After +1R the stop trails to breakeven. A 240-bar time stop closes a position that goes nowhere, and a 30-bar cooldown after a losing trade prevents immediate re-entry into the same dip.
- **Phases:** entry nodes are only active in the `entry` phase; the strategy moves to `manage` on `buy:filled` and back on `protect:closed`, so entry conditions cannot stack orders while a position is open.

All of the numbers above are document parameters (`trendPeriod`, `rsiPeriod`, `rsiEntry`, `stopAtr`, `targetR`, `size`) and can be swept without editing the graph.

## Reproduce the reported run

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Data is the deterministic synthetic catalog from the examples project (random walk, seed 7, starting price 50,000 USDT, 1-minute bars from 2025-01-01T00:01:00Z). No external data, no credentials.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/yy-ships-it-rsi-pullback-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/yy-ships-it-rsi-pullback-trend/backtest.json --output ./reports
```

Validation result on this run: `valid (0 warnings)`. The backtest writes `reports/yy-ships-it-rsi-pullback-trend/result.json`; the copy submitted here as `result.json` is that file.

Backtest assumptions, from `backtest.json`: simulated venue `SIM`, cash account, starting balances 1,000,000 USDT and 10 BTC, bar execution `ohlcPath`, instrument fees from the sample instrument (0.1% maker / 0.1% taker), no parameter overrides, 20,000 bars (2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z).

## Reported figures (checkable in `result.json`)

| Figure | Value |
|---|---|
| Iterations | 20,000 |
| Orders | 123 |
| Positions | 41 (40 closed, 1 open at the end) |
| Win rate | 37.5% (15 winners / 25 losers) |
| USDT PnL | −599.07 USDT (−0.06%) |
| Fees paid | 1,475.79 USDT |
| Max drawdown | 729.99 USDT (0.07%) |
| Profit factor | 0.61 |

## Honest limitations

This loses a little money on the supplied synthetic window, and the loss is mostly fees: 1,475.79 USDT of commissions against a −599.07 USDT result. A 1-minute RSI dip strategy trades often, and a random walk has no real pullback structure to harvest, so this run demonstrates the mechanics — trend filter, bracket, breakeven trail, time stop, cooldown, phase handling — rather than an edge. On a real venue the same graph should be re-run on archived candles at a slower timeframe (the document parameters make that a configuration change) before drawing any conclusion about profitability. Nothing here is financial advice.

AI disclosure: this strategy document, README and backtest were prepared with an AI assistant and then validated and backtested locally with the commands above; every figure is from that run.
