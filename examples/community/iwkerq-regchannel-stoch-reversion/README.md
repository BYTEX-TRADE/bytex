# Regression Channel Volume-Gated Stochastic Reversion

Long-only statistical mean-reversion strategy built as a Bytex v2 strategy document (`strategy.json`). It tracks price excursions below the lower boundary of a rolling 4-hour linear regression channel (`level.channel`), holds that setup in a stateful latch (`flow.latch`), and enters when Stochastic `%K` crosses above `%D` in oversold territory alongside an above-average volume spike measured via a rolling volume z-score (`ind.zscore` wired to `bars:volume`).

## Trading Logic

- **Market and timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Statistical channel and slope guard:** `level.channel(lookback=240, k=2.2)` computes a rolling linear regression line and ±2.2σ bands over the last 240 bars (4 hours on 1m bars). Entries require `regChan:slope >= 0` to avoid catching sharp downtrends.
- **Stateful excursion latch (`flow.latch`):** `stretched` arms whenever `bars:close <= regChan:lower` and resets if price returns to `regChan:mid` before a reversal signal triggers (and on phase entry).
- **Volume filter (`ind.zscore` on volume):** `volZ` computes a 30-bar rolling z-score of `bars:volume`. Entries require `volZ >= 1.0`, restricting trades to reversal bars with statistically elevated activity.
- **Entry trigger:** `ind.stoch(14, 3)` crosses `%K` above `%D` on bar close (`cond.cross`, `confirm: barClose`) while `%D <= 35` and `stretched` is armed.
- **Position sizing:** `act.order` market buy (`onlyWhenFlat: true`) sized via `riskPercent` (`0.25%` of free quote balance risked against a synthetic ATR stop computed with `ind.math`: `close - 4.5 * ATR(14)`), capped by `maxNotional: 25000` USDT and `maxPercentOfBalance: 5%`.
- **Exits and hard risk limits (`risk.exit` + guards):**
  - Initial stop: `4.5 * ATR(14)` below fill price (`anchor: entry`).
  - Profit target: `target: { unit: level }` anchored to `regChan:upper` at entry.
  - Breakeven lock: once unrealized profit reaches `1.0R`, moves the stop to entry plus `0.25%` to cover round-trip commissions.
  - Hard time stop: closes any position still open after `300` bars (5 hours on 1m bars).
  - Account guards: `risk.exposure(25000 USDT)`, `risk.maxPositions(1)`, `risk.cooldown(30)` after losing trades, and `risk.dailyLoss(1.0%)` per UTC day.
- **Phases:** `hunt` evaluates the reversion setup and transitions to `manage` on `buy:filled`; `manage` waits for `protect:closed` and returns to `hunt`.

## Reproduce the Backtest

Engine commit: `a0e400c` (`BYTEX 0.11.0`, `.NET 10`).

1. Validate the strategy document:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/iwkerq-regchannel-stoch-reversion/strategy.json
```

2. Generate the deterministic 20,000-bar sample catalog (`TestData.RandomWalkBars`, seed `7`, start price `50000`, `0.1%` maker/taker fees):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

3. Validate the document against the local catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/iwkerq-regchannel-stoch-reversion/strategy.json --catalog ./catalog
```

4. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/iwkerq-regchannel-stoch-reversion/backtest.json --output ./reports
```

The engine writes `./reports/iwkerq-regchannel-stoch-reversion/result.json`, matching the committed `result.json` in this folder.

## Reported Figures

Backtest window: `2025-01-01T00:01:00Z` to `2025-01-14T21:20:00Z` (20,000 1-minute bars, starting balances `1,000,000.00 USDT` and `10.00 BTC`).

| Metric | Value |
| --- | --- |
| Total orders | 145 |
| Total positions | 45 (45 closed, 0 open) |
| Win rate (closed) | 75.6% (34 winners, 11 losers) |
| Average trade duration | 2h 39m 12s |
| Starting balance (USDT / BTC) | 1,000,000.00 USDT / 10.00 BTC |
| Ending balance (USDT / BTC) | 1,003,408.79 USDT / 10.00 BTC |
| Realized PnL | +3,408.79 USDT |
| Unrealized PnL | 0.00 USDT |
| Total net PnL | +3,408.79 USDT (+0.34%) |
| Total commissions | 2,255.66 USDT |
| Maximum drawdown | 691.59 USDT (0.07%) |
| Sharpe ratio | 9.88 |
| Sortino ratio | 25.98 |
| Profit factor | 2.80 |
| Expectancy per closed trade | +75.75 USDT |

Note: the sample catalog is a synthetic random walk with mild positive drift, so positive metrics here demonstrate deterministic execution and risk wiring rather than live-market alpha.
