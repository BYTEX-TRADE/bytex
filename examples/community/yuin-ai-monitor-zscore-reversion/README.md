# Trend-Gated Z-score Reversion

A long-only mean-reversion strategy for the BYTEX strategy-document runtime. It buys a short-term washout only while the medium-term trend is still up, sizes by risk with a structural swing-low stop, and exits on a 3R target or a time stop.

This is an original strategy document, not a parameter modification of an example.

## Idea

A sharp 1-minute sell-off inside an established uptrend often reverts toward the recent mean. The strategy only takes that trade when three independent conditions agree:

1. **Statistically stretched** — the close is at least 2.5 standard deviations below its 30-bar mean.
2. **Oversold** — RSI(14) is below 30.
3. **Still in an uptrend** — EMA(50) is above EMA(200).

The entry is also blocked for 20 bars after a losing trade, which reduces re-entry into the same failed flush.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT`
- Candle series: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`
- 5,000 synthetic one-minute bars from the shipped sample catalog generator. Period: `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`.
- Starting balances: `100,000 USDT` and `1 BTC`; simulated cash venue with OHLC-path fills.

The synthetic sample is a seeded random walk, not a claim about live market performance. It is used because it is deterministic and the repository ships it for exactly this kind of reproducible check.

## Entry, exit, and sizing

- **Entry**: `cond.all` combines z-score below −2.5, RSI below 30, EMA(50) above EMA(200), and the loss cooldown.
- **Stop**: a 15-bar swing low (`level.range`) with a 2 ATR buffer. The stop is $2,000-level price risk; the position is sized with `riskPercent` = 0.5% of the account balance.
- **Target**: 3R from entry.
- **Time stop**: 120 bars.
- **Trail**: moves to breakeven after +1R.
- **Cooldown**: 20 bars after a losing trade.

## Parameters

| Parameter | Default | Meaning |
|---|---:|---|
| `zPeriod` | 30 | Z-score lookback in bars |
| `entryZ` | −2.5 | Minimum z-score stretch for entry |
| `rsiPeriod` | 14 | RSI lookback |
| `rsiCap` | 30 | Maximum RSI for entry |
| `trendFast` | 50 | Fast EMA for the trend gate |
| `trendSlow` | 200 | Slow EMA for the trend gate |
| `atrPeriod` | 14 | ATR lookback |
| `stopLookback` | 15 | Swing-low stop lookback |
| `atrMult` | 2 | ATR buffer below the swing low |
| `targetR` | 3 | Profit target in R |
| `riskPct` | 0.5 | Account risk per trade, in percent |
| `timeStopBars` | 120 | Maximum holding time |
| `cooldownBars` | 20 | Bars blocked after a loss |

## Reproduce

From the repository root, using .NET 10:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yuin-ai-monitor-zscore-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yuin-ai-monitor-zscore-reversion/backtest.json
```

The local verification used BYTEX Engine 1.0.3 at commit `3019939` with .NET SDK 10.0.405 on Windows 11 26300.

The result recorded in `result.json` is the engine report from the second command above (`reports/yuin-zscore-reversion-sample/result.json`).

## Recorded result

From the committed `result.json`:

```text
Orders:      16   Positions: 5 (closed 5, open 0)
Win rate:    20.0 %   Winners: 1   Losers: 4   Avg duration: 00:56:12
[USDT] start 100,000.00  end 98,926.5539697  pnl -1,073.4460303 (-1.07%)  fees 994.19889427
       max drawdown 1,599.14839711 (1.59%)  sharpe -7.59  sortino -8.08  profit factor 0.30
```

The strategy lost 1.07% on this synthetic sample. Reporting that is deliberate: the sample has no real edge to exploit, the strategy trades infrequently, and the result is shown without hiding the fees or the negative P&L. The submission is about the defined rules, the risk controls, the documentation, and the runnable artifact — not a claim that the strategy is profitable.

## Files

- `strategy.json` — BYTEX v2 strategy document.
- `backtest.json` — engine configuration for the 5,000-bar sample run.
- `result.json` — raw engine result from that run.
- `README.md` — this file.
