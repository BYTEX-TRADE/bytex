# RSI dip in an EMA uptrend

Original community strategy (JSON document, schema 2.0). AI-assisted; the contributor ran and checked every figure below.

## Idea
Buy short RSI dips only while the market is in an uptrend, instead of catching dips anywhere:
- Trend filter: close above EMA(100) on 1-minute bars.
- Entry: RSI(14) below 35 while the trend filter holds, market buy, only when flat.
- Sizing: risk 0.5% of balance to the stop, capped at 10% of balance notional.
- Exit: stop 0.5 ATR under the 30-bar range low, target 1.5R, trail to breakeven after 1R, time stop 240 bars.

Market: SIM BTCUSDT, 1-minute bars (retarget the instrument ref for a live venue).

## Reproduce
Engine commit: 0cc833d (BYTEX-TRADE/bytex). Synthetic catalog, generated data:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/bebeksekarat-rsi-dip-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/bebeksekarat-rsi-dip-trend/backtest.json --output ./reports
```

Run the backtest from this directory so `./catalog`, `./strategy.json` and `./reports` resolve as written in `backtest.json`.

## Reported result (result.json, USDT)
5000 bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z, start 1,000,000 USDT + 10 BTC.
Orders 18, positions 6 (all closed), win rate 0%, ending balance 998,227.47 USDT,
realized PnL -1,772.53 USDT (-0.18%), fees 1,198.78 USDT, max drawdown 1,772.53 USDT.

Honest read: on this short synthetic random-walk sample the dip entries kept getting
stopped and fees were two thirds of the loss. The entry is submitted as a runnable,
validated original document with reproducible figures, not as a profitable system.
