# Quiet-market snapback

Mean reversion with a regime gate. Most snapback strategies lose money the
same way: they keep buying dips inside a real downtrend. This one refuses to
trade unless the market is quiet first.

## The idea

Three conditions must all hold on a completed 1-minute bar:

1. **Quiet market** — ADX(14) below 25. No strong trend, so a stretched price
   is more likely noise than the start of a move.
2. **Stretched** — RSI(14) below 35. The dip has actually hurt.
3. **Snapback, not knife-catching** — the close crosses back *above* the lower
   Bollinger band (20, 2σ). Entry waits for the first sign of recovery
   instead of buying while price is still falling through the band.

## Risk rules

- Position size: risk 0.5% of balance to the stop (`riskPercent`), with a
  hard ceiling of 10% of balance in notional (`maxPercentOfBalance`). The
  ceiling matters: the stop is close to entry, so uncapped risk sizing
  produces very large positions and the commissions eat the strategy. My
  first run without the ceiling paid 17,836 USDT in fees on a 1,000,000 USDT
  account in 3.5 days.
- Stop: 1 ATR below the lower Bollinger band at entry.
- Target: 1.5R. Stop moves to breakeven after +1R.
- Time stop: 240 bars. A snapback that has not snapped in four hours is not
  a snapback.
- One position at a time (`onlyWhenFlat`), long only, market orders.

## Market and data

SIM BTCUSDT, 1-minute bars, generated sample catalog (the same synthetic
random-walk data the shipped examples use — no edge is claimed from it).
Starting balances 1,000,000 USDT + 10 BTC, default SIM fees and fills
(book depth, partial fills).

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/masonclawd-quiet-snapback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/masonclawd-quiet-snapback/backtest.json \
  --output ./reports
```

## Result (result.json, this run)

Period 2025-01-01T00:01Z → 2025-01-04T11:20Z, 5,000 bars:

| Figure | Value |
| --- | --- |
| Orders | 36 |
| Positions (closed / open) | 12 / 0 |
| Win rate | 25.0% (3 winners, 9 losers) |
| USDT start → end | 1,000,000.00 → 997,933.53 |
| Realized PnL | −2,066.47 USDT (−0.21%) |
| Commissions | 2,397.69 USDT |
| Max drawdown | 2,089.89 USDT (0.21%) |
| Profit factor | 0.14 |

Read it honestly: on a random walk there is no mean reversion to harvest, so
the strategy loses roughly its fee bill — commissions (2,397.69) exceed the
net loss (2,066.47). That is the point of submitting it with these numbers
instead of tuned ones. The parameters worth exploring on real ranging-market
data are `adxCap` (how quiet is quiet), `rsiCap`, and the fee ceiling; on
this dataset, tuning them would just be fitting noise.

## AI disclosure

AI assisted with writing the strategy document and this README. The document
was validated with the Engine's own validator (0 warnings) and the backtest
above was actually run; figures are copied from the Engine's result.json.
