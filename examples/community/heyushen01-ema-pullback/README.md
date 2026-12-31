# EMA pullback with range filter

Long-only trend-pullback strategy as a version 2 strategy document
(`strategy.json`). Unlike the shipped `ema-cross` example (buy the cross, sell
the cross back), this entry waits for a pullback inside an established uptrend
and only buys the reclaim, with a range filter, RSI confirmation, ATR-based
risk sizing and guarded exits.

- Market: `SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- Direction: long only, spot semantics, no leverage, one position at a time
- Engine commit used for the reported run: `861579d4de8e525087ecb58f7569b8584a2b1ac3` (Engine 1.0.3)

## Entry (all conditions, evaluated on bar close)

1. Trend: EMA(10) > EMA(30) and the 5-bar slope of EMA(30) is positive.
2. Range filter: close is in the upper half of the 50-bar range
   (`level.range`, current bar excluded), i.e. above the range midpoint.
3. Pullback reclaim: close crosses back above EMA(10) (`cond.cross`, barClose).
4. Momentum: RSI(14) is between 50 and 70 at the reclaim bar.
5. Guards: 10-bar cooldown after any close (`risk.cooldown`) and a 3%
   daily-loss limit (`risk.dailyLoss`, percent of balance) must both allow entry.

## Exit and risk

- Sizing: `riskPercent` 1% of balance against a stop 1.5 x ATR(14) below the
  signal close, capped at 25% of balance (`maxPercentOfBalance`).
- Protection (`risk.exit`): stop anchored at entry minus 1.5 x ATR(14),
  target 2R, stop trailed to breakeven after +1R, 240-bar time stop.
- Trend exit: EMA(10) crossing below EMA(30) closes the position (`act.close`).

### Simplifications versus the original design notes (honest list)

- The pullback "touch" is the reclaim cross itself; there is no separate
  "low touched EMA10 +/-0.15% within the last 3 bars" band check.
- RSI confirmation is "50 < RSI(14) < 70 on the reclaim bar", not an RSI
  cross-up-through-50 event.
- Scale-out at +1R/+2R is replaced by the breakeven trail after +1R plus the
  2R target, because a level-triggered `act.scaleOut` would need verified
  once-per-position semantics before it is safe to ship.

## Parameters

| Parameter | Default | Range |
| --- | --- | --- |
| fastEma | 10 | 5-20 |
| slowEma | 30 | 20-60 |
| rangePeriod | 50 | 30-100 |
| atrMult | 1.5 | 1.0-2.5 |
| riskPct | 1 | 0.25-2 |
| cooldownBars | 10 | 0-30 |
| dailyLossPct | 3 | 0.5-10 |

Defaults are prior choices; no grid search was run.

## Reproduce

From the repository root (requires the .NET 10 SDK):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/heyushen01-ema-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/heyushen01-ema-pullback/backtest.json --output ./reports
```

Data: the generated sample catalog above (5,000 synthetic 1-minute bars,
SIM/BTCUSDT). Starting balances 1,000,000 USDT + 10 BTC, cash account, engine
default simulated fees/fills (taker commissions as reported in `result.json`).
No credentials, no live orders.

## Reported result (from `result.json`, USDT)

- Validate: `EMA pullback with range filter: valid (0 warnings)`
- Period 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5,000 iterations
- Orders 265, fills 1,207, positions 75 (all closed), win rate 26.7% (20/55)
- Ending balance 972,019.19 USDT, PnL -27,980.81 USDT (-2.80%)
- Commissions 35,674.54 USDT; max drawdown 27,980.81 USDT (2.80%)

The loss is dominated by commissions: on 1-minute synthetic bars the ATR stop
is tight, so 1%-risk sizing produces large notionals (up to the 25% cap) and
the simulated taker fee is paid 75 times. These figures only prove the
document validates, runs and is self-consistent on synthetic data; they are
not evidence of real-market performance. Anyone taking this further should
re-run on archived real data, at a slower timeframe, with the fee model on.

## Risks

Pullback entries catch falling knives in a genuine reversal; the ATR stop,
1% risk cap and daily-loss guard bound the planned loss, but gaps and
slippage can exceed it. 1-minute trading is extremely fee-sensitive, as the
result above shows. Research example only, not investment advice.

## AI disclosure

Drafted with AI assistance under human supervision (GitHub @HEYUSHEN01,
Discord heyushen01033992). All figures are copied from the engine's own
`result.json` produced by the commands above.
