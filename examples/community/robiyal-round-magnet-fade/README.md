# Round-number magnet fade + circuit-breaker drawdown

Long-only mean reversion at round-number support, built as a JSON strategy
document (schema 2.0). The idea is not a new signal family — it is the
execution and risk wrapper around a simple magnet level: entries are laddered
toward the level instead of taken at market, and a daily-loss circuit breaker
plus a post-loss cooldown decide when the strategy is allowed to try again.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, simulated venue).
- Input: 1-minute last-price bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`),
  evaluated at each bar close.
- The shipped backtest runs on the Engine's generated sample series (see
  "Data" below), so the figures demonstrate mechanics and reproducibility,
  not live-market edge.

## Entry conditions (all must hold on the same bar close)

1. **Near the magnet** — the close is above the nearest round level below it
   (`level.round`, step 1,000 USDT) and within 0.2% of that level
   (`ind.distance` in percent).
2. **Rejection** — the bar is a bullish pin bar (`cond.pattern.pinBar`,
   wick at least 45% of range, body at most 40%).
3. **Washed out** — RSI(14) is below 45, so the fade is not bought into
   strength.

## Execution

- `act.ladder` places 3 post-only limit buys spread from the signal close
  down to the round level, total notional 20,000 USDT (hard ceiling via
  `maxNotional`). The deeper the dip toward the magnet, the more of the
  ladder fills; if price bounces immediately, only the top step fills.
- Unfilled ladder steps are cancelled after 360 bars (`cond.time.afterBars`
  + `act.cancel` scope `entries`), and any resting entries are cancelled
  when the position closes, so a stale ladder can never re-enter on its own.

## Exit and risk rules

- **Stop** — 0.35% under the round level (`risk.exit`, level anchor). If the
  magnet breaks, the trade is wrong and exits there.
- **Target** — 1.5R from the average entry (the exit re-prices from the
  average as ladder steps add). After +1R the stop trails to breakeven.
- **Time stop** — 720 bars (12 hours of 1-minute bars).
- **One position at a time** — `risk.maxPositions` max 1 gates the trigger.
- **Daily-loss circuit breaker** — `risk.dailyLoss` at 0.5% of free balance
  per UTC day. Once the day's realised loss reaches the limit, no new
  entries that day, however good the next setup looks.
- **Post-loss cooldown** — `risk.cooldown` blocks entries for 240 bars
  (4 hours) after any losing close. In the shipped run this demonstrably
  binds: the shortest gap between a losing close and the next entry is
  247 minutes. The daily-loss breaker was armed but never triggered in
  this sample (worst day −77.03 USDT against a 500 USDT limit); it is a
  guard for the day the level keeps breaking, not a fitted parameter.

## Data

Generated series from the Engine's own sample generator — no external data,
no subscription. Deterministic: `TestData.RandomWalkBars`, seed 7, start
price 50,000 USDT, 20,000 one-minute bars from 2025-01-01T00:01:00Z.
Regenerate the catalog exactly as in the commands below; the same seed
produces the same bars on any machine. Note the generator has a slight
upward drift, which flatters a long-only fade — treat the result as a
mechanics check, not a performance claim.

## Reproduce

Engine commit `0cc833d` (the commit this directory was added on top of).
From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/robiyal-round-magnet-fade/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/robiyal-round-magnet-fade/backtest.json --output ./reports
```

Paths in `backtest.json` are relative to the repository root, matching the
commands above. The run writes `reports/robiyal-round-magnet-fade/result.json`;
the submitted `result.json` is that file from this exact run. Rerunning
reproduces identical fills and figures (only the run timestamps and elapsed
time differ) — verified locally with two consecutive runs.

## Reported figures (check these in `result.json`)

Currency USDT, starting balance 100,000 USDT, instrument fees as configured
in the sample catalog (maker/taker 0.1%), simulated fills.

| Figure | Value |
| --- | ---: |
| Period | 2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z (20,000 bars) |
| Orders | 185 |
| Fills | 102 |
| Positions | 35 (34 closed, 1 open at end) |
| Win rate (closed) | 70.6% (24 winners, 10 losers) |
| Exit reasons | 23 target, 10 stop, 1 time stop |
| Realised PnL | +1,077.03 USDT |
| Total PnL (incl. unrealised) | +1,117.43 USDT (+1.12%) |
| Commissions | 861.69 USDT |
| Max drawdown | 211.76 USDT (0.21%) |
| Profit factor | 2.91 |
| Largest winner / loser | +322.59 / −79.76 USDT |

The ending USDT cash balance in `result.json` is 94,410.44 because one
position (0.070853 BTC) was still open at the end; total PnL above includes
its unrealised value.

## Parameters

All parameters live in `strategy.json` and are pinned again in
`backtest.json` `parameterOverrides`: `roundStep` 1000, `nearPct` 0.2,
`rsiCap` 45, `ladderLevels` 3, `notional` 20000, `stopBufferPct` 0.35,
`targetR` 1.5, `dailyLossPct` 0.5, `cooldownBars` 240,
`ladderExpiryBars` 360, `timeStopBars` 720.
