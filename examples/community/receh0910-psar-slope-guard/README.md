# PSAR flip, slope-guarded (receh0910)

Long-only Parabolic SAR flip entries on SIM BTCUSDT 1-minute bars, taken only
when the slower trend agrees and at most about once a day.

## Idea

A raw PSAR flip on 1-minute bars fires constantly and the fees eat the account:
on the data below, the same document with a 240-bar cooldown took 64 positions
and paid 1,270.03 USDT in commissions to finish down. Two guards fix that:

- **Slope guard:** the percent slope of EMA(60) over 10 bars must be positive,
  so a flip against the prevailing drift is skipped.
- **Cooldown:** 1,440 bars (one day) after any close before the next entry.
  With it, the run below took 14 positions and paid 280.50 USDT in fees.

## Rules

- Entry: close crosses above the PSAR(0.02, 0.2) level on a bar close, EMA(60)
  percent slope (10 bars) > 0, cooldown elapsed, flat only. Market buy.
- Sizing: risk 0.5% of balance against the stop, capped at 10% of free balance.
- Exit: stop under the SAR level (0.5 ATR buffer), 2.5R target, breakeven
  trail after 1R, 720-bar time stop.

## Reproduce

Engine commit `a0e400c`, .NET SDK 10.0.405. The data is the repository's
seeded synthetic catalog: 20,000 SIM BTCUSDT 1m bars from 2025-01-01T00:01Z,
100,000 USDT starting balance, default simulated fees/fills.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/receh0910-psar-slope-guard/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/receh0910-psar-slope-guard/backtest.json --output ./reports
```

## Result (`result.json`, USDT)

42 orders, 14 positions (all closed), 50.0% win rate, ending balance
100,101.34 USDT (+0.10%), commissions 280.50 USDT, max drawdown 217.30 USDT
(0.22%), profit factor 1.41.

Caveat: the sample catalog is synthetic with upward drift, so this proves the
document validates, runs and reproduces — not a real-market edge. AI tools
were used to draft this entry; every figure above was produced by running the
commands shown.
