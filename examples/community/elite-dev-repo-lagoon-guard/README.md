# Lagoon Guard

Long-only BTC dip buying that refuses to catch falling knives. It buys a
statistical dip only inside a calm uptrend regime, sizes by volatility, and
stops trading after losses. The point is drawdown control, not prediction:
the evidence below shows it losing far less than naive mean reversion, and
it honestly does not beat buy-and-hold in a bull year.

## Rules (BTC, 1h candles)

Entry, all required:
- Z-score of close over 20 bars below -2 (a real dip, not noise)
- RSI(14) below 35 (oversold confirmation)
- ADX(14) below 22 (regime filter: no strong downtrend to fight)
- EMA50 above EMA200 (long-term uptrend intact)

Risk:
- Position sized so a stop-out costs 0.5% of balance (`riskPercent`),
  capped at 25% of balance notional. Volatility sizing via ATR stop distance.
- Stop 1.5 x ATR(14) below entry.
- Exit when z-score recovers above -0.5, or after 48 bars (time stop).
- Drawdown kill-switch: daily loss limit 2% of balance blocks new entries;
  24-bar cooldown after a losing close. In the evidence backtest an
  additional 8% peak-drawdown halt with 7-day cooldown was applied.

## Evidence backtest (external, reproducible)

Data: Coinbase Exchange public BTC-USD 1h candles, 2024-01-01 to
2026-01-01, 17,540 bars, fetched from the public candles endpoint.
Costs: 0.10% fee + 0.05% slippage per side. Entry at next bar open.
Parameters fixed before the out-of-sample year; 2024 is in-sample,
2025 is out-of-sample. Baselines: buy-and-hold, and naive mean reversion
(z < -2 entry, z > 0 exit, fixed 25% size, 5% stop, same costs).

| Period | Buy-hold | Lagoon Guard | Naive MR |
| --- | --- | --- | --- |
| 2024 in-sample | +103.0% | -5.1%, 35 trades, max DD 5.7% | -8.2%, 183 trades, max DD 13.9% |
| 2025 out-of-sample | -7.0% | -0.55%, 25 trades, max DD 2.3% | -14.1%, 183 trades, max DD 15.1% |
| Full 2024-2025 | +90.6% | -5.6%, 60 trades, max DD 5.9% | -21.1%, 366 trades, max DD 23.9% |

2025 quarters (guard): Q1 +0.30%, Q2 +0.18%, Q3 -0.48%, Q4 -0.55%.
Fees paid (guard, full): about 2,893 USDT on 100,000 starting balance,
versus about 16,469 for naive. Stop-outs: 36 of 60 guard trades.

## Where it fails

- Bull markets: it sits in cash while price runs. 2024 buy-hold made
  +103%; this made -5.1%. It is a capital-preservation overlay, not alpha.
- Choppy sideways markets with repeated false dips: 60% of trades lose;
  the edge, such as it is, is small losses and rare participation.
- Gap moves through the ATR stop: backtest fills at the stop; live gaps
  fill worse.
- Parameter sensitivity was not optimised; thresholds are round numbers
  chosen a priori, which is deliberate anti-overfit, at the cost of return.

## Engine run (reproducible)

Engine commit: 3019939dab7045b6fc9102ba1a93f1e6407f760e
Data: Coinbase Exchange public BTC-USD 1h candles, 2024-01-01 to
2026-01-01, 17,540 bars. Coinbase candle order is
time, low, high, open, close, volume; converted to CSV columns
timestamp (unix_ms), open, high, low, close, volume.
CSV sha256: 624aa09a5c316c8685c4d96115fa02479910ccf0ba5bd880f8b39d763b76667a

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc_1h.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/elite-dev-repo-lagoon-guard/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/elite-dev-repo-lagoon-guard/backtest.json --output ./reports
```

Validate result: `Lagoon Guard: valid (0 warnings)`.

Engine result (`result.json` in this directory, USDT, 100,000 start):
47 positions, 9 winners / 38 losers, win rate 19.1%, ending balance
90,009.92 USDT, PnL -9,990.08 (-9.99%), max drawdown 9.99%,
fees 2,227.89 USDT, 112 orders, 17,540 iterations.

The engine figure is worse than the external evidence model above
(-5.6% full period). Differences: engine fill/stop handling, rejected
stop orders when the trigger is already through the market, and exit
timing. Both are reported; the engine `result.json` is the figure a
reviewer can reproduce with the commands above. Raw profit is not the
claim: the claim is bounded participation, 47 trades in two years,
with regime, sizing and kill-switch rules that are explicit and checkable.
