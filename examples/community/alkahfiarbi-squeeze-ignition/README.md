# Squeeze ignition

Long-only volatility-expansion strategy as a Bytex strategy document (JSON, no C#).

## Idea

Most band breakouts on one-minute bars are noise. This strategy only buys the
breakout when three independent witnesses agree that a real trend is igniting:

1. **Volatility expansion** — the close crosses above the upper Bollinger band
   (20 bars, 2 sigma), confirmed at the bar close.
2. **Trend strength** — ADX(14) is above 25 and +DI is above -DI, so the move
   has directional strength behind it, not just a single spike.
3. **Fair-value agreement** — price is above VWAP, so buyers are in control of
   the session, not fighting it.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` in the submitted backtest; retarget by
  editing the one `marketKey` in `strategy.json`.
- Input: 1-minute bars (`minute/1/last/provider`).

## Entry and exit

- **Entry:** market buy, only when flat, when all three conditions above hold
  on the same bar close. A 30-bar cooldown after any close and a daily loss
  cap of 5,000 quote currency keep it out of chop after losses.
- **Sizing:** risk-percent — 0.5% of the balance risked against the stop
  distance, capped at 25% of the free quote balance.
- **Stop:** 1.5 ATR below the Bollinger middle band (the level wired into both
  the order's stop input for sizing and the exit node's stop level).
- **Target:** 2.5R. **Trail:** to breakeven after 1R. **Time stop:** 240 bars.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| `bbPeriod` | 20 | Bollinger period (bars) |
| `bbK` | 2 | Bollinger width (sigma) |
| `adxMin` | 25 | Minimum ADX to enter |
| `atrMult` | 1.5 | Stop distance under the middle band (ATR) |
| `riskPct` | 0.5 | Percent of balance risked per trade |
| `cooldownBars` | 30 | Bars to wait after a close before re-entering |

## Reproduce the backtest

Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Data: the engine's
own synthetic sample catalog (seeded generator, not real market data),
20,000 one-minute bars. Starting balances 1,000,000 USDT + 10 BTC, simulated
venue fees and fills as configured by the SIM venue.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/alkahfiarbi-squeeze-ignition/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/alkahfiarbi-squeeze-ignition/backtest.json --output ./reports
```

## Result (`result.json`, run twice, identical figures)

- Period: 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z, 20,000 iterations
- Orders: 213; positions: 68 closed, 0 open; win rate 51.5% (35W / 33L)
- USDT: 1,000,000.00 → 1,038,417.05, PnL +38,417.05 (+3.84%), fees 34,736.63
- Max drawdown: 8,809.18 USDT (0.86%); profit factor 2.07; expectancy +564.96 USDT

This is synthetic data with a strong embedded trend, so the profit figure says
little about live markets; the point of the submission is the entry logic, the
risk rules, and a backtest a reviewer can reproduce exactly. Fees ate almost
as much as the gross edge — on real data the ADX gate and the cooldown are
what keep the trade count (and therefore the fee bill) down.

Written with AI assistance; every command above was actually run and the
figures come from those runs.
