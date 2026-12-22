# Data instructions

`backtest.py` accepts any OHLC CSV with this exact header, oldest candle
first, one row per candle:

```csv
open,high,low,close
100.0,101.2,99.4,100.8
100.8,102.0,100.1,101.5
```

Ways to get such a file (use only data you are allowed to use):

1. Export candles from your exchange/broker charting tool as CSV and keep
   only the four columns above, in that order.
2. Bytex Engine: run the same parameters from `config.json` in the
   Engine backtest/paper flow and export the candle series it used, so
   the local result and the Engine result cover identical data.
3. Public sample datasets: any OHLC sample you have rights to use works;
   record asset, timeframe, period, fees and slippage next to the result
   so others can reproduce it.

Always record, together with any result you share: asset, timeframe,
start/end dates, number of candles, `config.json` contents, fee and
slippage assumptions. A return number without those is not reproducible.

Running with no argument uses deterministic synthetic data (seed 42)
only to prove the code runs end-to-end. That is not market data and its
result must never be quoted as strategy performance.
