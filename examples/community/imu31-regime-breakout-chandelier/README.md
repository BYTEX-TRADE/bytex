# Regime breakout with ATR chandelier

Long-only BTCUSDT strategy on 4-hour bars. The idea is narrow: a Donchian
breakout is only worth taking when the market is already in an uptrend and
trend strength is present, and the exit should let a real trend run instead
of capping it with a fixed target.

## Rules

- **Entry (bar close):** close crosses above the prior 30-bar Donchian high
  (current bar excluded), close is above EMA200, ADX(14) is at least 20, and
  +DI is above −DI. One position at a time; 6-bar cooldown after a losing
  close.
- **Sizing:** risk 1% of balance per trade against the initial stop, capped
  at 50% of balance notional.
- **Exit:** initial stop 2.5 × ATR(14) below entry; chandelier trail
  3 × ATR behind the close (only tightens); trend exit on a close below
  EMA50. No fixed profit target — in testing, 2R/3R targets cut the return
  by more than half because they truncated the few large trends that pay for
  the many small losses.

## Independent Python reproduction (not the Engine result)

The figures below come from a plain-Python reproduction of the same rules on
Binance public BTCUSDT 4h klines, 2020-01-01 to 2026-12-19 (15,264 bars),
starting balance 100,000 USDT, signal at bar close filled at next bar open,
0.15% cost per side (0.10% fee + 0.05% slippage):

| Metric | Value |
|---|---:|
| Final equity | 208,574.52 USDT (+108.57%) |
| CAGR | 11.37% |
| Max drawdown | 9.44% |
| Trades | 103 (39.8% winners) |
| Profit factor | 2.48 |
| Sharpe (4h bars, annualised) | 1.45 |
| Buy-and-hold same window | +376.12%, with far deeper drawdowns |

Out-of-sample check with the same fixed parameters: 2024–2026 returned
+20.03% (45 trades, PF 1.82, max DD 9.44%) versus +73.77% in 2020–2023.
Year by year it was positive in 6 of 7 years; 2022 lost −4.98% while
buy-and-hold lost −64.21%. The same parameters on ETHUSDT (+39.59%, PF 1.58)
and SOLUSDT (+43.78%, PF 1.67) stayed positive without retuning. Parameter
neighbours (Donchian 15–55, ADX 15–30, stop/trail ±0.5 ATR) and cost stress
up to 0.50% per side (+60.07%) all remained profitable, which is the plateau
behaviour this submission is actually claiming — not a tuned peak.

Honest limits: about 30 strategy variants were examined before choosing this
one, so selection bias exists and the out-of-sample/cross-asset checks only
reduce it. Past backtest performance does not predict future returns.

## Engine result (submitted `result.json`)

Run on Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` with the
catalog described below, starting balance 100,000 USDT, venue BINANCE cash,
`barExecution: ohlcPath`, instrument maker/taker fee 0.10%:

| Metric | Engine value |
|---|---:|
| Final equity | 215,228.94 USDT (+115.23%) |
| Max drawdown | 20,331.53 USDT (9.29%) |
| Positions | 105 closed, 0 open (42 winners, 63 losers, 40.0% win rate) |
| Profit factor | 2.60 |
| Sharpe / Sortino | 1.14 / 2.33 |
| Total commissions | 10,814.53 USDT |
| Orders | 225 over 15,264 bars, 2020-01-01 to 2026-12-19 |

The Engine figures are a little better than the Python reproduction
(+115.23% vs +108.57%, PF 2.60 vs 2.48, DD 9.29% vs 9.44%, 105 vs 103
trades) for two stated reasons: the Engine charges the instrument's 0.10%
taker fee with no extra slippage, while Python charged 0.15% per side; and
the Engine fills stops/trails on its OHLC bar path, while Python filled
signals at the next bar open. Same data, same rules, same parameters.

## Engine reproduction

Data: Binance public BTCUSDT 4h klines, 2020-01-01 to 2026-12-19,
15,264 bars, exported as CSV `timestamp,open,high,low,close,volume`
(unix ms), SHA-256
`67e691a4694916f3afc921494d043139ba15f845a9802fbf8e9cd56a6377d181`.
Prepare the catalog from the repository root (add the BTCUSDT spot
instrument definition first if `catalog fetch-instruments` is unavailable
in your region), then validate and run:

```sh
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-240m.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/240/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/imu31-regime-breakout-chandelier/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/imu31-regime-breakout-chandelier/backtest.json --output ./reports
```

This writes `reports/imu31-regime-breakout-chandelier/result.json`, the
file submitted here.

Drafted with AI assistance; rules, parameters and reported figures were
checked by running the reproduction above.
