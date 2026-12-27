# Inside-bar breakout with mother-bar stop

Directory name: `examples/community/cryptox076-ux-inside-bar-breakout/`.

## Idea

An *inside bar* is a bar whose whole range sits inside the previous bar's range: its high is lower than the previous high, and its low is higher than the previous low. It shows a pause in which neither buyers nor sellers extended the range. The bar before the inside bar is the *mother bar*.

The strategy treats a close above the mother bar's high on the bar right after the inside bar as a sign that buyers won the pause, and only takes that signal when the medium-term trend is rising. The mother bar's low is the natural point where the idea is wrong, so the stop goes just below it. The target is set as a multiple of that initial risk.

As far as the pull request titles show (checked 2026-12-25 across all 974 pull requests on BYTEX-TRADE/bytex), no other community strategy uses inside bars or mother bars.

## Market and timeframe

- Market: `bx-market:v2/SIM/BTCUSDT`, simulated cash account on venue `SIM`.
- Candles: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars).
- Long only.

## Entry

On each closed bar, looking back:
- `prev1` = the previous bar, `prev2` = the bar before that (the mother bar).
- Inside bar: `prev1.high < prev2.high` **and** `prev1.low > prev2.low`.
- Breakout: the current bar's close `>` `prev2.high`.
- Trend filter: the slope of the 50-period EMA over the last 10 bars is positive (`ind.slope` with `percent: true`).
- Risk gates: `risk.cooldown` allows entries only when at least 15 bars have passed since the last losing position closed; `risk.dailyLoss` blocks new entries once the UTC day's realized loss reaches 1,500 USDT.

When all of these hold and the strategy is flat (`onlyWhenFlat: true`), it buys 0.25 BTC at market.

## Exit and risk rules

- Stop: at the mother bar's low (`prev2.low`), moved a further 0.05% away (`risk.exit`, anchor `level`).
- Target: 2R, i.e. twice the distance from entry to the stop.
- Time stop: close the position after 60 bars if neither stop nor target was hit.
- Position size: fixed 0.25 BTC per trade.
- Cooldown: 15 bars after a losing trade.
- Daily loss limit: 1,500 USDT realized loss per UTC day.

All parameters are declared in `strategy.json` and can be overridden.

## Data

Generated locally with the repository's own sample generator (seeded random walk, seed 7, start price 50,000, starting 2025-01-01 00:00 UTC):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

This writes 20,000 one-minute bars covering 2025-01-01 00:01 UTC to 2025-01-14 21:20 UTC. SHA-256 of the generated files:

```
1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a  catalog/instruments/bx-market%3Av2%2FSIM%2FBTCUSDT.json
db9950cc7e7fde1fb839f047041faf9c152eb2558ec474ee74fff2884837b4a3  catalog/bars/bx-candle%3Av2%2FSIM%2FBTCUSDT%2Fminute%2F1%2Flast%2Fprovider/commits/34fcab200e6c4b8f8d2c024b0a2408f9.json
360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93  catalog/bars/bx-candle%3Av2%2FSIM%2FBTCUSDT%2Fminute%2F1%2Flast%2Fprovider/segments/30dc3fe0ed3245fa9aea3c9a5da2a041.parquet
```

Engine: commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Engine 1.0.1), .NET SDK 10.0.405, Debian 13 x86_64.

Starting balances: 1,000,000 USDT and 10 BTC. Fill model: venue `barExecution: ohlcPath`, as in `examples/configs/backtest-ema-cross.json`. No parameter overrides and no extra seed in the backtest configuration.

## Commands

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/cryptox076-ux-inside-bar-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/cryptox076-ux-inside-bar-breakout/backtest.json --output ./reports
```

The result is written to `reports/inside-bar-breakout/result.json`. `result.json` in this directory is the output of that run.

## Result

`documents validate`: `Inside-bar breakout with mother-bar stop: valid (0 warnings)`.

```
Backtest inside-bar-breakout (BACKTESTER-001)
  Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-14T21:20:00.0000000Z
  Iterations:  20000
  Orders:      597   Positions: 188 (closed 187, open 1)
  Win rate:    39.6 %   Winners: 74   Losers: 113   Avg duration: 00:29:26.9518716
  [USDT] start 1,000,000.00  end 972,096.64257862  pnl -4,238.17492138 (-0.42%)  realized -4,286.35492138  unrealized 48.18  fees 6,581.92568426
           max drawdown 4,355.33429201 (0.44%)  sharpe -21.00  sortino -12.87  profit factor 0.48  expectancy -22.80
```

Figures a reviewer can check:
- Fills: 436 (from `result.json`, `fills` array). Orders: 597. Positions: 188, of which 187 closed.
- Final USDT balance: 972,096.64257862 USDT. Realized P&L: -4,286.35492138 USDT. Fees: 6,581.92568426 USDT.
- Maximum drawdown: 4,355.33429201 USDT (0.44%).
- Closed positions by exit reason: 92 stop, 62 target, 33 market (time stop or end-of-run close), plus 1 still open.

The run was repeated three times. Apart from the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`), `result.json` was identical each time.

Honest note: on this synthetic random walk the strategy loses money after fees. The entry has no edge on data without real volatility compression, and the 1-minute timeframe makes fees large relative to the moves. The daily loss limit of 1,500 USDT was never reached, because no single day lost more than about 666 USDT. The submission is meant to show a clear, reproducible rule set with explicit risk controls, not a profitable result.
