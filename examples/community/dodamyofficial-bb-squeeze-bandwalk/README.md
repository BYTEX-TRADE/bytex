# BB squeeze latch band-walk

A Bollinger squeeze arms a latch; the first close above the upper band while the middle band is
rising enters long, sized by the same ATR stop the exit node places, with a 2.5R target, an ATR
trail from 1R, a cooldown after a loss and a daily loss limit.

## Idea

Bollinger bands alternate between contraction and expansion. A squeeze alone says nothing about
direction, and an upper-band close alone is a common noise event. This document joins the two in
time: a `flow.latch` is set when the bandwidth (the `ind.bbands` `width` output) falls to
`squeezeZ` standard deviations below its own rolling mean, and it stays set until the entry phase
is entered again (after a closed position). Only while that latch is on can a band walk start.

The entry itself is `cond.cross` of the close above the upper band, confirmed at the bar close, and
gated by two more conditions: the middle band's `ind.slope` over `slopeBars` must be positive (the
squeeze has to expand upward, not sideways), and `risk.cooldown` / `risk.dailyLoss` must both be
satisfied. A `cond.all` chain of two 2-input nodes combines the four checks because `cond.all`
carries four inputs.

Risk is one price. Two `ind.math` nodes compute `stopPrice = close - atrMult × ATR(atrPeriod)` on
the signal bar, and that single output is wired to both `act.order:stop` (so the `riskPercent`
size is the distance to the stop that will actually rest) and `risk.exit:stopLevel`. Without that
shared node the sizing distance and the resting stop would drift apart whenever the anchor is
relative. The position is protected by a stop-market order at `stopPrice`, a limit target at
`targetR` × the risk distance, and a trail that starts at `trailAfterR` and follows the close at
`trailAtr` × ATR, only ever tightening. A time stop of `timeStopBars` bounds a position that
neither level nor trail resolves.

`buy:filled` moves the document to the `manage` phase and `protect:closed` returns it to `entry`,
which resets the latch: the next trade needs a new squeeze. The `riskPercent` sizing has a
`maxNotional` ceiling; in this synthetic sample every entry reaches it (estimated notional
99,999.91–99,999.998 USDT), so the ceiling is what sizes each position, about 2 BTC.

This is a mechanics proof on deterministic synthetic data, not a profit claim. The sample
instrument charges 0.10% taker on both sides, and with this trade frequency the commissions
(9,413.58 USDT) are far larger than the net result (3,245.50 USDT).

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, the deterministic sample catalog).
- Candle series: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, 20,000 one-minute bars,
  2025-01-01 00:01 UTC → 2025-01-14 21:20 UTC.
- Evaluation: bar close of the 1-minute series (default `barClose`).
- Venue: SIM, cash account, starting balances 1,000,000 USDT and 10 BTC.

## Rules

| Part | Rule |
| --- | --- |
| Squeeze | `ind.bbands` (period `bbPeriod`, k `bbK`); `width` → `ind.zscore` over `zPeriod` bars; `squeeze = z < squeezeZ` |
| Arming latch | `flow.latch` set by `squeeze`, reset when the `entry` phase is entered (`resetOnPhaseEntry`); the latch is in the `entry` phase, so it is re-armed only by a fresh squeeze after every closed position |
| Trend gate | `ind.slope` of the middle band over `slopeBars` bars > 0 |
| Breakout trigger | `cond.cross` of close above the upper band, `direction: above`, `confirm: barClose` |
| Risk gates | `risk.cooldown` (`cooldownBars` after a losing close), `risk.dailyLoss` (`dailyLossPct` % of free balance, UTC day), both must be true |
| Entry | `act.order` buy, market, `onlyWhenFlat`, `sizing: riskPercent` `riskPct` with `maxNotional` ceiling, stop input = `stopPrice` |
| Stop price | `ind.atr` (`atrPeriod`) × `atrMult`, subtracted from the signal close by `ind.math`; fed to both `act.order:stop` and `risk.exit:stopLevel` |
| Exit | `risk.exit`: stop anchored at `stopLevel`, target `targetR` R, trail enabled from `trailAfterR` R to `trailAtr` × ATR behind the close, time stop `timeStopBars` bars |
| Phases | `entry` (squeeze, latch, slope, rising, breakout, gates, all-of, entry) → `manage` on `buy:filled`; back to `entry` on `protect:closed` |

## Parameters

`bbPeriod` 20 · `bbK` 2 · `zPeriod` 240 · `squeezeZ` -1.5 · `slopeBars` 20 · `atrPeriod` 14 ·
`atrMult` 2 · `riskPct` 1 · `maxNotional` 100000 · `targetR` 2.5 · `trailAfterR` 1 · `trailAtr` 2 ·
`timeStopBars` 720 · `cooldownBars` 240 · `dailyLossPct` 2. All are document parameters, so a sweep
needs no edit to the graph.

## Reproduce

Engine: BYTEX Engine 1.0.1, commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`.
From the repository root:

```
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/dodamyofficial-bb-squeeze-bandwalk/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/dodamyofficial-bb-squeeze-bandwalk/backtest.json --output ./reports
```

The run writes `reports/dodamyofficial-bb-squeeze-bandwalk/result.json`, which is the `result.json`
in this directory (`runId` in `backtest.json` is `dodamyofficial-bb-squeeze-bandwalk`). Data:
generated by `write-sample-catalog` (deterministic random walk, seed 7, start price 50,000, 1-minute
bars); no download and nothing to redistribute. Starting balances 1,000,000 USDT + 10 BTC, cash
account; fees are the sample instrument's schedule, 0.10% maker and taker.

## Figures to check (from `result.json`)

- Bars: 20,000 · orders: 141 · fills: 290 (283 taker, 7 maker) · positions: 47 closed, 0 open.
- Win rate 72.3% (34 winners, 13 losers); average winner 335.999 USDT, average loser -629.114 USDT;
  largest winner 1,080.049 USDT, largest loser -709.252 USDT; expectancy 69.053 USDT per trade;
  average duration 1 h 27 m (5,203 s).
- USDT: start 1,000,000.00 → end 1,003,245.49503249, total PnL +3,245.49503249 (+0.32%), realised
  +3,245.49503249, unrealised 0; commissions 9,413.57910135 USDT; max drawdown 2,850.21771852
  (0.28%); Sharpe 3.47, Sortino 6.23, profit factor 1.40.
- BTC account unchanged: 10 → 10 BTC.
- Exit mix (`positions[].exitReason`): 44 via the stop order and 3 at the target. Of the 44 stops,
  31 closed at a profit after the trail had moved the stop above the entry and 13 were the initial
  stop; the 720-bar time stop never fired.
- First trade, for a spot check: buy `O-20250101-062700-001-001-1` filled 2.002408 BTC at
  49,952.6416216775 (estimated notional 99,999.95515880 USDT, sizing reference 49,939.85), stop
  trigger 49,697.88 (two ATRs below the signal close), target limit 50,593.74, stop filled at
  49,717.93850950456 → realised -669.55 USDT. (The target's `quantity` in `result.json` reads
  0.031328 because the exit node resizes the resting target as the stop's partial fills shrink the
  position, and the order was cancelled when the stop closed it.)
- Determinism: running the same configuration twice gave an identical `result.json` apart from the
  run timestamps and elapsed time.
