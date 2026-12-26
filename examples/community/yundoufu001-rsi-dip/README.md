# RSI dip buyer

Mean-reversion dip buyer for BTCUSDT on 1-minute bars.

## Idea
Short-term oversold dips in a liquid market often snap back. This strategy
waits for the 14-period RSI to fall below 30, then buys a fixed 0.01 BTC at
market while flat. Every entry is protected by a 1% stop-loss and a 2%
take-profit (`risk.exit`), so risk per trade is capped at roughly 1% of the
position value plus fees.

- Market / timeframe: SIM BTCUSDT, 1-minute bars (retarget the instrument in
  `strategy.json` for a live venue).
- Entry: RSI(14) < 30 at bar close, only when flat.
- Exit: stop -1% from fill, target +2% from fill.
- Sizing: fixed 0.01 BTC per trade (`size` parameter).

## Reproduce
From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yundoufu001-rsi-dip/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yundoufu001-rsi-dip/backtest.json --output ./reports
```

Data: the synthetic sample catalog written by `write-sample-catalog`
(5000 seeded 1-minute bars, 2025-01-01 to 2025-01-04). Starting balances
1,000,000 USDT + 10 BTC, default SIM fees/fills.

## Reported result (result.json)
- Orders: 21, positions: 7 (6 closed, 1 open), win rate 66.7%
- USDT realized PnL: +24.07 USDT, fees 6.92 USDT
- USDT ending balance: 999,450.11 (open 0.01 BTC position marked separately)
- Max drawdown: 13.22 USDT

Currency/units: USDT for PnL and balances; position size in BTC.
