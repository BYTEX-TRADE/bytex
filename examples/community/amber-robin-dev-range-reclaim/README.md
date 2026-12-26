# Range-regime Bollinger reclaim

A long-only mean-reversion strategy document (Engine strategy document format
v2, no C#) for BTC/USDT spot on 1-minute bars. It is built around one idea the
shipped examples do not use: **only fade an extreme when the market is not
trending**. The breakout-retest example buys strength in a trend; this entry
does the opposite and refuses to trade while ADX says a trend is in force.

## Rules

Entry (all four, evaluated at bar close, only while flat):

1. **Reclaim** — the close crosses back above the lower Bollinger band
   (20 bars, 2σ) after closing below it. Buying the reclaim, not the first
   touch, means the dip has already stopped making new extremes.
2. **Ranging regime** — ADX(14) below 22. In a strong downtrend a lower-band
   reclaim is usually a pause, not a bottom, so the strategy stands aside.
3. **Washed out** — RSI(14) below 45 at entry, so the bounce has not already
   happened without us.
4. **Cooldown** — no entry for 12 bars after a losing position closes.

Exit (`risk.exit`, placed when the position opens):

- **Target:** the Bollinger middle band — the mean the trade is betting on
  reverting to (`target.unit = level`, wired to `bb:middle`).
- **Stop:** the lower band minus 0.5 × ATR(14), so a fresh close through the
  band with room to spare ends the trade.
- **Time stop:** 60 bars. A mean reversion that has not reverted in an hour
  of 1-minute bars is a different trade than the one entered.
- No trailing stop: the target is a level, not a trend to ride.

Sizing: `riskPercent` 0.5% of balance per trade measured to the stop,
capped at 25% of balance notional (`maxPercentOfBalance`). One position at a
time (`onlyWhenFlat`, entry/manage phases).

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `bbPeriod` | 20 | Bollinger lookback (bars) |
| `bbK` | 2 | Bollinger width (σ) |
| `adxCap` | 22 | Trade only while ADX(14) is below this |
| `rsiCap` | 45 | RSI(14) must be below this at entry |
| `atrMult` | 0.5 | Stop offset below the lower band, in ATR |
| `riskPct` | 0.5 | Percent of balance risked to the stop |

## Reproduce

Engine commit: `0cc833d` (the hackathon claims commit this was written
against). Data: the examples project's deterministic synthetic catalog —
seed 7, start price 50,000 USDT, 1-minute SIM BTCUSDT bars from
2025-01-01 UTC (`TestData.RandomWalkBars`). Synthetic data measures the
mechanics, not a real venue; no performance claim is made from it.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/amber-robin-dev-range-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/amber-robin-dev-range-reclaim/backtest.json --output ./reports
```

`backtest.json`: SIM cash account, starting balances 100,000 USDT + 1 BTC,
instrument maker/taker fee 0.1% (the SIM instrument definition), no parameter
overrides — the defaults above are what ran.

## Result

`result.json` in this directory is the Engine's JSON result from the run
above. Figures a reviewer can check (USDT):

- Fills: 25 (27 orders)
- Closed positions: 9 (0 winners, 9 losers on this synthetic window)
- Final account value: 99,531.08 USDT (PnL -468.92 USDT, -0.47%; fees 449.06 USDT of that — the 0.1% SIM fee on 1-minute churn dominates, which is exactly the kind of cost this harness exists to expose)
- Maximum drawdown: 468.92 USDT (0.47%)

AI use: yes — AI-assisted development on behalf of the account owner.
GitHub: @amber-robin-dev · Discord: dike5272
