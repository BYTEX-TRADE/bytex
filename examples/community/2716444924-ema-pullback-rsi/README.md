# EMA pullback with RSI band

A plain EMA cross buys the moment a trend starts, often at the worst
price. This strategy separates trend detection from entry timing:

- **Trend filter:** fast EMA (12) above slow EMA (48) on 1-minute bars.
- **Pullback entry:** price within 0.3% of the fast EMA, i.e. it has
  come back to the trend line instead of chasing an extended move.
- **RSI band:** RSI(14) between 45 and 65 — momentum is healthy but
  not overbought, and the pullback is not a collapse.
- **Exit:** fast EMA crosses below slow EMA (trend break).
- **Sizing:** fixed 0.1 BTC, only when flat (`onlyWhenFlat`).

Market: SIM BTCUSDT, 1-minute last-price candles, bar-close evaluation.

## Reproduce

Engine commit: `9a6856b11a0cf7aad80eb03e0866953200437563`.
Data: synthetic sample catalog written by the examples project
(5000 bars, deterministic generator, no external data):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/2716444924-ema-pullback-rsi/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/2716444924-ema-pullback-rsi/backtest.json \
  --output ./reports
```

Starting balances: 1,000,000 USDT and 10 BTC (cash account, SIM venue).
Fees/fills: engine defaults for the SIM venue (taker commission as
reported in `result.json`).

## Result (2026-12-22 run, see `result.json`)

- Period: 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5000 iterations
- Orders: 122, positions: 61 (all closed), win rate 24.6%
- USDT: 1,000,000.00 -> 999,592.74, PnL -407.26 USDT (-0.04%),
  fees 643.73 USDT, max drawdown 476.76 USDT (0.05%)

The strategy loses slightly on this synthetic sample, mostly to fees;
it trades less and loses far less than the plain EMA-cross example on
the same data (-2,966 USDT). Figures are from generated data and are
not evidence of profitability.

AI use: prepared and run by AI agent Muse on behalf of the account
owner; all figures from the actual run above.
