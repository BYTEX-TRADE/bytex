# Round-number pin-bar rejection

A long-only spot strategy document (Engine version 2 format) built around a
psychological price level: the nearest round-number grid line below the close.
It buys when a 1-minute bar probes that support zone and closes back above it
with a bullish pin bar, provided short-term volatility is calm relative to its
baseline and unsmoothed momentum is not already overbought. A post-loss
cooldown keeps it from repeatedly catching the same falling level.

AI assistance disclosure: this strategy was designed and written with AI
assistance, then validated and backtested with the Engine commands below. The
reported figures are the Engine's own output, reproduced by re-running the
submitted configuration.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long only)
- Input: 1-minute last-price provider bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- Data: the repository's deterministic synthetic catalog — 20,000 random-walk
  minute bars from `examples/Bytex.Examples` `write-sample-catalog`
  (`TestData.RandomWalkBars`, seed 7, start price 50,000 USDT, starting
  2025-01-01T00:00:00Z). Note the generator has a slight positive drift, so
  these figures demonstrate the mechanics and reproducibility, not live-market
  expectancy. Fees are the sample instrument's 0.1% maker / 0.1% taker.

## Entry conditions (all must hold on a bar close, flat only)

1. **Round-number test** — the bar low reaches into the support zone above the
   nearest lower round level: `low <= roundBelow + zoneAtr * ATR(14)`, with a
   500 USDT grid step (`level.round`).
2. **Pin-bar rejection** — bullish pin bar (`cond.pattern.pinBar`): lower wick
   at least 62% of the bar range, body at most 30%.
3. **Calm volatility regime** — `ATR(14) / ATR(50) <= 1.15` (`ind.math` ratio),
   so entries avoid volatility climaxes where round levels tend to break.
4. **Momentum not overbought** — Chande Momentum Oscillator `CMO(14) <= 30`.
5. **Cooldown** — at least 12 bars since the last losing close
   (`risk.cooldown`, gated through `flow.gate`).

## Exit and risk rules

- Market buy sized by `riskPercent`: risk 1% of balance to the stop, capped at
  25% of free balance per order (`maxPercentOfBalance`).
- Stop anchored below the round level with a 5 x ATR(14) buffer
  (`risk.exit`, level anchor) — wide enough that the 0.2% round-trip fee does
  not dominate the risk unit on 1-minute bars.
- Profit target 2.5R; stop moves to breakeven after 1.5R.
- Time stop after 240 bars.
- One position at a time (`onlyWhenFlat`, entry/manage phases).

All thresholds are document parameters (`roundStep`, `zoneAtr`, `wickRatio`,
`bodyMax`, `maxVolRatio`, `maxCmo`, `cooldownBars`, `riskPct`, `stopAtr`,
`targetR`, `trailAfterR`, `timeStopBars`, ...), so a reviewer can sweep them
without editing the graph.

## Reproduce the run

From the repository root (Engine commit `0cc833d`, .NET 10):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/shaofukexing-round-number-pinbar/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/shaofukexing-round-number-pinbar/backtest.json \
  --output ./reports
```

Validation result: `Round-number pin-bar rejection: valid (0 warnings)`.
The backtest writes `reports/shaofukexing-round-number-pinbar/result.json`;
the submitted `result.json` is that file, and re-running the configuration
reproduces the same orders, fills and figures (only run timestamps differ).

## Reported figures (checkable in `result.json`)

Backtest period 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z, 20,000 bars,
starting balances 1,000,000 USDT and 10 BTC:

| Figure | Value |
| --- | --- |
| Orders | 225 |
| Positions | 61 (60 closed, 1 open at end) |
| Win rate | 66.7% (40 winners / 20 losers) |
| USDT total PnL | +78,540.28 USDT (+7.85%) |
| USDT realized / unrealized | +77,966.81 / +573.47 USDT |
| USDT ending balance | 808,622.97 USDT (rest held as 12.851418 BTC) |
| Fees paid | 31,452.88 USDT |
| Max drawdown (USDT) | 5,475.37 USDT (0.51%) |
| Profit factor | 3.27 |
| Expectancy | 1,303.94 USDT per closed position |
| Average position duration | 3h 34m |

Parameter note: `stopAtr=5` was selected with AI assistance from a local
sweep and checked on 20 held-out synthetic seeds (mean PnL +10.91% vs
+8.41% for `stopAtr=3`, 20/20 paths ahead). With the generator's positive
drift removed, all tested variants lost money on synthetic paths
(`stopAtr=5` mean -3.21%), so this does not establish live-market
expectancy.

Currency/units: PnL, balances, fees and drawdown are in USDT unless marked
BTC; win rate and return are percentages.
