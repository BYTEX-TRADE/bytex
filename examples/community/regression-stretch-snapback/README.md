# Regression stretch snapback

Buys when price stretches far below its linear regression line while the
regression itself still points up and fits well. A stretched rubber band
inside a real uptrend, not a falling knife: slope and rSquared gates keep it
out of downtrends and noise.

- Market: SIM BTCUSDT, 1 minute bars (synthetic sample catalog, 5000 bars)
- Entry: distance(price, linreg(60)) below -0.35% AND slope above 0 AND
  rSquared above 0.5, flat only
- Size: fixed 0.2 BTC
- Exit: 1.2% stop, 2.4% target, 180 bar time stop (risk.exit bracket)
- Starting balance: 100,000 USDT

## Reproduce

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/regression-stretch-snapback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/regression-stretch-snapback/backtest.json --output ./reports
```

## Result (result.json)

5000 bars, 2025-01-01 to 2025-01-04. Orders 24, positions 6 closed,
win rate 66.7%. End balance 100,201.65 USDT, realized PnL +201.65 USDT,
fees 125.69 USDT, max drawdown 130.85 USDT, profit factor 3.78.
Synthetic data; figures are the engine output, not a profitability claim.

AI disclosure: AI tools drafted the document and this README; the validator
and backtest were run locally and the figures above are the engine output.
