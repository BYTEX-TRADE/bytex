# Quiet-tape stretch fade

In a quiet, trendless tape this fades one distortion — price stretched at
least 2 standard deviations below its 50-bar mean — only after a first sign
of reversal, and it stops on a 1.5 ATR stop, a 1.5R target, a 240-bar time
stop, or a 2% realised loss on the day.

Long only, spot, 1-minute bars, evaluated on closed bars only. The market
order is placed after the signal bar closes, so fills happen on later bars,
never inside the bar that produced the signal.

## What each condition is for

| Condition | Role |
| --- | --- |
| ADX(14) < 20 | Regime gate, checked first. Mean reversion is only attempted when there is no trend worth respecting; in a trending tape a 2-sigma stretch is usually continuation, not a bargain. |
| Z-score of close (50 bars) < −2 | The distortion being faded. One deviation measure only — no second oscillator stacked on top of it. |
| Close above the previous bar's high | The single reversal confirmation. The strategy never buys the stretch itself and never fades on an oscillator reading alone; sellers must first fail to hold price down for one bar. |
| Stop 1.5 × ATR(14) under the fill | Invalidation, sized to current noise (inside the usual 1.0–2.0 ATR band). |
| Target 1.5R | Reward-to-risk of 1.5, so the break-even win rate before costs is 40%. |
| Time stop 240 bars | If the stretch has not reverted in 4 hours of 1-minute bars, the premise is stale and the position is closed. |
| Cooldown 30 bars after a losing close; daily loss limit 2% of balance | Losing-streak brakes. No martingale, no averaging down, no adding to a loser — the document has no node that can do any of those. |

The 40-bar range low is wired only as the sizing reference for the
risk-percent calculation; it is not a signal.

## Risk rules (numbers)

- Risk per trade: `riskPercent` is set to 1 as an upper-bound sizing input, referenced to the 40-bar range low rather than the ATR stop. In this sample the 25% notional cap bound every trade (notional 24,869.72–25,001.34 USDT), so the realised loss if the stop was hit was 100.78–108.83 USDT, about 0.10–0.11% of balance — not 1%.
- Notional cap: 25% of the free quote balance per order, spot cash account —
  effective leverage at most 0.25×, no borrowed funds.
- At most 1 open position (`risk.maxPositions` max 1, plus `onlyWhenFlat`).
- Daily stop: no new entries after a 2% realised loss on the UTC day.
- Cooldown: 30 bars after any losing close.
- Parameters: five, all round textbook values (ADX 20, z −2, stop 1.5 ATR,
  target 1.5R, risk input 1). These are the five exposed parameters; fixed constants (ADX 14, z window 50, ATR 14, range 40, cooldown 30, daily limit 2%, notional cap 25%, time stop 240) are separate. Nothing was fitted to the sample below.

## Where it fails

- A quiet tape that starts trending down: ADX lags, so the first fade can be
  bought into the start of a real move. The ATR stop and the daily loss
  limit are what bound that case, not the entry logic.
- Volatility expansion: a 2-sigma stretch in a suddenly widening
  distribution is not extreme any more; the z-score normalises by a 50-bar
  window that may be too calm.
- Costs: at 1-minute frequency the edge per trade is small next to a 0.1%
  taker fee. Round-trip fees were about 49.7–50.0 USDT per position, which
  is 55.0–66.6% of the target width (2.25 × ATR, 0.301–0.364% of price) —
  far above a 20% cost-ratio ceiling. Keeping fees under 20% of the target
  would need ATR of at least 0.444% of price; this sample ran 0.134–0.162%.
  The realised payoff was average win 35.12 / average loss 104.85 = 0.335,
  a 74.9% break-even win rate after costs against 33.3% realised. The run
  below lost 523.71 USDT of which 448.63 USDT was fees — roughly flat
  before costs, negative after them. Stop fills in the simulation are at
  the trigger price exactly (zero slippage assumed). Any live version
  would need cheaper execution, a slower timeframe, or a minimum-volatility
  gate; this submission makes no profitability claim.

## Backtest in this directory

Generated data only — a synthetic random walk, which by construction has no
mean reversion to exploit, so treat the figures as a plumbing and cost
check, not as evidence about real markets.

- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Data: `write-sample-catalog ./catalog 100000` from `examples/Bytex.Examples`
  (SIM BTCUSDT, 1-minute bars, start price 50,000 USDT, fixed seed 7,
  2025-01-01T00:01Z to 2025-03-11T10:40Z). No seed parameter exists on the
  command; the generator's seed is hard-coded to 7 in `TestData.RandomWalkBars`.
- Account: SIM cash, starting balance 100,000 USDT, no BTC. Instrument fees
  from the sample catalog: 0.1% maker / 0.1% taker. Market entries, resting
  stop/target exits, simulated fills as the Engine models them.
- No parameter overrides: `backtest.json` runs the document defaults.

Figures a reviewer can check in `result.json` (all money in USDT):

| Figure | Value |
| --- | --- |
| Fills | 19 (27 orders, 9 positions, all closed) |
| Final account value | 99,476.29 USDT (start 100,000 USDT, −0.52%) |
| Maximum drawdown | 622.42 USDT (0.62%) |
| Fees paid | 448.63 USDT |
| Win rate | 33.3% (3 of 9) vs 40% break-even at 1.5R before costs |

The cooldown, daily-loss stop and time stop are in the document but did not trigger in this sample (longest hold 46 bars). Re-running the configuration reproduced `result.json` exactly apart from the
run timestamps and elapsed time.

### Sensitivity (±20% per parameter, same data)

| Change | Positions | Win rate | Final value (USDT) | Max drawdown (USDT) |
| --- | ---: | ---: | ---: | ---: |
| Defaults | 9 | 33.3% | 99,476.29 | 622.42 |
| adxMax 16 (−20%) | 0 | — | 100,000.00 | 0.00 |
| adxMax 24 (+20%) | 16 | 37.5% | 99,155.55 | 942.84 |
| zEntry −1.6 (−20%) | 52 | 46.2% | 97,950.28 | 2,172.02 |
| zEntry −2.4 (+20%) | 1 | 0.0% | 99,890.67 | 109.33 |
| atrMult 1.2 (−20%) | 9 | 22.2% | 99,370.66 | 629.34 |
| atrMult 1.8 (+20%) | 9 | 55.6% | 99,792.97 | 324.20 |
| rrTarget 1.2 (−20%) | 9 | 33.3% | 99,425.41 | 655.17 |
| rrTarget 1.8 (+20%) | 9 | 33.3% | 99,527.20 | 589.66 |

Honest reading: the exit parameters move the result only modestly, but the
entry thresholds are fragile on this sample — ±20% changes the trade count
from 0 to 52. With 9 trades nothing here is statistically meaningful, and
the thresholds were left at round values rather than tuned to this seed.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 100000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/eagizoku-netizen-quiet-tape-stretch-fade/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/eagizoku-netizen-quiet-tape-stretch-fade/backtest.json --output ./reports
```

The validator reports `valid (0 warnings)`. The backtest writes
`reports/eagizoku-netizen-quiet-tape-stretch-fade/result.json`; the copy in this
directory is that file from the run reported above.
