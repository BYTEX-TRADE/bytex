# Squeeze Release Breakout

Long-only volatility-compression breakout built as a Bytex v2 strategy document (`strategy.json`). The idea: a market that has compressed (Bollinger Bands inside the Keltner Channel) tends to move when it expands, but most expansions fail. This strategy arms on compression and only pays for the expansion when three independent confirmations line up on the same bar close: price breaks the prior Donchian high, ADX says a directional trend is present with +DI above -DI, and the Money Flow Index shows volume-backed buying that is not yet exhausted.

## Trading logic

- **Market and timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Squeeze arm (`flow.latch`):** `ind.bbands(20, 2)` fully inside `ind.keltner(20, 1.5, atrPeriod 10)` sets the latch. A close below the Keltner middle line resets it, so a squeeze that resolves downward does not leave a stale long setup armed. The latch also resets on phase entry.
- **Breakout trigger:** close crosses above `ind.donchian(20, excludeCurrent: true)` upper band on bar close (`cond.cross`, `confirm: barClose`), so the current bar can break the channel formed by completed bars.
- **Trend filter:** `ind.adx(14)` above 18 and `plusDi` above `minusDi`.
- **Money-flow filter:** `ind.mfi(14)` between 50 and 85: buying pressure present, not exhausted.
- **Position sizing:** `act.order` market buy, `onlyWhenFlat`, `riskPercent` 0.5% of the free quote balance risked against the Donchian midpoint stop, capped by `maxNotional: 25000` USDT and `maxPercentOfBalance: 2.5%` so a near stop cannot stake the whole balance.
- **Exits and guards (`risk.exit`):** stop at the Donchian midpoint minus 0.5 ATR(14), target 2.5R, trail to breakeven after 1R, hard time stop after 240 bars. Account guards: `risk.maxPositions(1)`, `risk.cooldown(30)` after a losing trade, `risk.dailyLoss(1% of balance)` per UTC day.
- **Phases:** `hunt` evaluates the setup and moves to `manage` on `buy:filled`; `manage` returns to `hunt` on `protect:closed`.

## Reproduce the backtest

Engine commit: `a0e400c` (BYTEX 0.11.0, .NET 10).

1. Validate the strategy document:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/mocatob-squeeze-release/strategy.json
```

2. Generate the deterministic 5,000-bar sample catalog (`TestData.RandomWalkBars`, seed 7, start price 50000, 0.1% maker/taker fees):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

3. Validate the document against the local catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/mocatob-squeeze-release/strategy.json --catalog ./catalog
```

4. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/mocatob-squeeze-release/backtest.json --output ./reports
```

The engine writes `./reports/mocatob-squeeze-release/result.json`, matching the committed `result.json` in this folder (run timestamps and elapsed time aside).

## Reported figures

Backtest window: `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z` (5,000 1-minute bars, starting balances `1,000,000 USDT` and `10 BTC`, fees 0.1% maker/taker).

| Metric | Value |
| --- | --- |
| Total orders | 71 |
| Total positions | 22 (21 closed, 1 open) |
| Win rate (closed) | 38.1% (8 winners, 13 losers) |
| Average trade duration | 2h 02m |
| Ending balance (USDT / BTC) | 992,548.98 USDT / 10.13 BTC |
| Realized PnL | +251.67 USDT |
| Unrealized PnL | -28.57 USDT |
| Total net PnL | +223.10 USDT (+0.02%) |
| Total commissions | 1,093.59 USDT |
| Maximum drawdown | 609.15 USDT (0.06%) |
| Sharpe ratio | 1.64 |
| Sortino ratio | 3.98 |
| Profit factor | 1.31 |
| Expectancy per closed trade | +17.03 USDT |

The ending USDT balance is below the start because the last position is still open as BTC inventory (10.13 BTC); total PnL above is the figure that accounts for it. Note: the sample catalog is a synthetic seeded random walk, so these numbers demonstrate deterministic execution and risk wiring, not live-market alpha. The low win rate with a profit factor above 1 is the expected shape for a breakout system: many small stopped attempts, fewer larger expansions.

AI disclosure: I use AI tools, and I run and verify everything myself before submitting.
