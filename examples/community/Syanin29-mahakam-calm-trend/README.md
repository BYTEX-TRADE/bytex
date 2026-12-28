# Mahakam Calm Trend

A slow, long-only trend strategy as a version 2 strategy document
(`strategy.json`). It is built to trade rarely and to refuse bad entries
rather than to chase every cross: the EMA pair is slow (55/144 on 1-minute
bars), momentum must be warm but not hot, and every position carries an
ATR stop, a 2R target, a breakeven trail and a time stop.

## Rules

- **Market / input:** BTCUSDT spot, 1-minute bars (`bx-market:v2/SIM/BTCUSDT`
  in the backtest; retarget the instrument ref for a live venue).
- **Entry (all must hold on the bar close):**
  - EMA(55) crosses above EMA(144), and EMA(55) is above EMA(144);
  - RSI(14) between 45 and 68 inclusive (warm momentum, not overbought);
  - 30-bar cooldown after a losing close has expired;
  - the day's realised loss is under 1% of balance (`risk.dailyLoss`);
  - no other open position (`risk.maxPositions` = 1, `onlyWhenFlat`).
- **Sizing:** 2% of free balance per entry, capped at 2%
  (`percentOfBalance` with `maxPercentOfBalance`).
- **Exit / protection (`risk.exit`):** stop 2 x ATR(14) below entry,
  target 2R, trail to breakeven after +1R, time stop 720 bars. The
  position also closes if EMA(55) crosses below EMA(144) or RSI(14)
  reaches 78.

Parameters `fast`, `slow`, `rsiPeriod`, `atrPeriod` are document
parameters and can be swept with `parameterOverrides`.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
The backtest uses the repository's own generated sample catalog
(deterministic random walk, seed 7 in `examples/Bytex.Examples/TestData.cs`),
so no external data or account is needed:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Syanin29-mahakam-calm-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Syanin29-mahakam-calm-trend/backtest.json --output ./reports
```

`backtest.json`: SIM cash account, starting balances 100,000 USDT + 1 BTC,
20,000 generated 1-minute bars from 2025-01-01, instrument maker/taker
fees 0.1% as defined by the sample instrument. `result.json` is the
Engine's JSON result from exactly that configuration.

## Result (checkable figures, USDT)

- Iterations 20,000; orders 115; positions 36 (16 winners, 20 losers,
  win rate 44.4%).
- Ending balance 99,931.46 USDT, PnL -68.54 USDT (-0.07%),
  fees 144.05 USDT, max drawdown 83.97 USDT (0.08%),
  profit factor 0.60, expectancy -1.90 USDT.

Honest note: on this synthetic random-walk series the strategy loses
slightly after fees, like the EMA-cross example does on its series
(-0.30% there). The design goal shown here is the risk shape — few
trades, bounded drawdown (0.08% vs 0.31% for the example run on 5,000
bars), every position protected — not a profit claim on generated data.
Faster parameters (21/55) traded 111 times and lost -401.26 USDT on the
same data; the slow pair is the submitted default for that reason.

AI tools were used to draft the document; it was validated and
backtested by me with the commands above.
