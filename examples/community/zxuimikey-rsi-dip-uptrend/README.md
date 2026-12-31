# RSI dip in an uptrend

Long-only mean reversion inside a trend. Most RSI-dip strategies buy every
oversold print, including the ones in a downtrend where "oversold" keeps
getting more oversold. This one refuses to: a dip is only bought while price
is above a slow EMA, so the strategy is flat by construction in a downtrend.

- Market / timeframe: BTCUSDT, 1-minute bars (document is symbol-agnostic;
  retarget by editing the instrument ref).
- Entry: close > EMA(100) **and** RSI(14) < 38, market buy, only when flat.
- Exit: RSI(14) > 62, close all. No averaging down, one position at a time.
- Size: fixed 0.1 BTC (parameter `size`). Risk rule is the trend filter plus
  fixed size; there is deliberately no stop, the exit is momentum recovery,
  which is the main weakness to watch in a sharp reversal.

## Reproduce

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zxuimikey-rsi-dip-uptrend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zxuimikey-rsi-dip-uptrend/backtest.json --output ./reports
```

The backtest config expects a local catalog with SIM BTCUSDT 1-minute bars
(`./catalog`), same layout as `examples/configs/backtest-document.json`.

## Reference result (independent, not the engine)

`backtest_reference.py` re-implements the same rules in plain Python over
deterministic synthetic bars (seed 42, 3000 bars, start 50000 USDT, fee
0.05%/side) so the logic can be checked without market data:
7 closed trades, 6 wins, final equity 100444.10 USDT from 100000 USDT,
max drawdown 173.74 USDT. Full trade list in `result-reference.json`.
Synthetic data proves the logic runs and is reproducible; it is not evidence
the strategy makes money on a real market. The engine `result.json` from the
config above is the figure to compare on real catalog data.

AI tools were used to draft this strategy and reference script; the logic was
run and checked before submission.

## Engine result (actually run, 2026-12-31)

`documents validate` against the sample catalog: **valid (0 warnings)**
(after fixing the exit transition to the real `act.close` port `exit:filled`;
`exit:closed` is rejected with `TRANSITION_INVALID`).
Engine backtest on the repo's synthetic sample catalog (5000 SIM BTCUSDT
1-minute bars, 100000 USDT): 22 orders, 11 closed positions, win rate
27.3%, PnL **-146.67 USDT (-0.15%)**, fees 119.54 USDT, max drawdown
160.81 USDT. Full engine output in `result.json`. Honest read: on this
short synthetic window the strategy loses after fees; the trend filter kept
the drawdown small but did not make it profitable.
