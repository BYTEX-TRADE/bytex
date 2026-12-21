# RSI trend dip

Original community strategy for the BYTEX DoraHacks hackathon (Community strategy track).

## Idea

Buy an oversold dip only while the larger trend is up, instead of catching a
falling knife in a downtrend. The strategy document (`strategy.json`, Engine
version 2 format) combines three independent pieces:

- **Entry trigger:** RSI(14) below 35 (oversold) on 1-minute BTCUSDT bars.
- **Trend filter:** the close must be above the EMA(100), so entries only fire
  inside an uptrend.
- **Risk:** position sized by 0.1% risk per trade; stop below the 20-bar range
  low with a 0.5 ATR buffer; target 2R; trail to breakeven after 1R. One
  position at a time (`onlyWhenFlat`, entry/manage phases).

All parameters (RSI period/level, trend EMA, stop lookback, ATR buffer, risk
percent) are document parameters and can be swept.

## Reproduce

Engine: BYTEX 1.0.1, commit `1aa9c57`. Data: the repository's synthetic sample
catalog (deterministic random walk written by the examples project), 5,000
1-minute SIM/BTCUSDT bars. Starting balances: 1,000,000 USDT + 10 BTC, cash
account, simulated venue default fees/fills.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/cuucuan-rsi-trend-dip/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/cuucuan-rsi-trend-dip/strategy.json
cd examples/community/cuucuan-rsi-trend-dip
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`result.json` in this directory is the Engine result of that exact run.
Figures a reviewer can check are quoted in the pull request description
(fills, final account value in USDT, maximum drawdown).

This is a wiring-and-risk example on synthetic data, not a claim of
profitability on live markets.
