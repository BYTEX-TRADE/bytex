# TEMA trend with RSI overheat filter

Long-only trend following on 1-minute BTC/USDT bars. Entry: fast TEMA(10)
crosses above slow EMA(30) while RSI(14) < 70, fixed 0.5 BTC, only when flat.
Exit: TEMA crosses below the EMA, or RSI(14) > 80. No leverage, no shorting.

Note: this uses the `ind.tema` document node added by the TEMA indicator
submission; on a tree without it the validator will reject the document.

## Reproduce

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/compromise-tema-rsi-pullback/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/compromise-tema-rsi-pullback/backtest.json --output ./reports
```

Data: the seeded synthetic random-walk catalog written by
`write-sample-catalog` (5000 one-minute bars, SIM/BTCUSDT), starting balances
1,000,000 USDT + 10 BTC, engine default fees/fills, `ohlcPath` bar execution.

## Result (result.json, this run)

5000 iterations, 301 orders, 151 positions (150 closed), win rate 17.3%.
USDT ending balance 963,393.42, total PnL -7,844.53 USDT (-0.78%),
commissions 7,970.74 USDT, max drawdown 7,888.75 USDT (0.79%).
Honest read: on this synthetic random walk the strategy over-trades and fees
dominate; the RSI gate does not rescue it. Figures are reproducible from the
commands above, not a claim of profitability.
