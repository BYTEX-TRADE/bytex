# ATR-VWAP reversion

Long-only mean reversion to the session VWAP on 1-minute bars. When the close
stretches more than 4 ATR(14) below VWAP on a volume spike (bar volume at
least 3x the trailing 20-bar average), buy 0.1 BTC; exit when price recovers
to VWAP + 0.5 ATR, or stop out 1.5 ATR below entry. Cash account, no leverage.

## Backtest (real data, reproducible)

Data: OKX public history candles, BTC-USDT 1m, 10,000 bars,
2026-12-18T19:00Z to 2026-12-25T17:39Z, fetched from
`https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1m`
(paginated with `after`), CSV sha256
`8e8d9934bb2988c785eaedd58d99b2ca020708822a3d7497fdf80b5ae5a2c8bd`.
Starting balances 1,000,000 USDT + 10 BTC, taker fee 0.1% (example instrument).

Run (strategy also wired into the examples host for reproduction):

```sh
BYTEX_CSV=/path/to/okx-btcusdt-1m.csv dotnet run --project examples/Bytex.Examples -- backtest-atr-vwap
```

Result: 94 orders, 47 positions (46 closed), win rate 39.1%,
PnL -391.98 USDT (-0.04%), fees 432.94 USDT, max drawdown 456.34 USDT.
Honest read: gross edge is roughly fee-sized at 1m with 0.1% taker fees;
the parameter sweep (deviation 2/3/4 x volume 1.5/2/3) was negative
throughout, least-bad at the submitted defaults. Not tuned to the sample
beyond picking the least-bad grid point; treat as a working, checkable
baseline rather than a profitable system.
