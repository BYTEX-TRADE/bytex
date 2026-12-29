# Squeeze release with fee-aware cooldown

A long-only volatility-expansion strategy document. It does not buy every
Bollinger-band breakout: the setup first has to *arm* during a genuine
compression, and it stands down after losses so that taker fees do not
compound in chop.

## Idea

1. **Arm on compression.** Bollinger bandwidth (20, 2) is converted to a
   z-score against its own last 100 bars. When the z-score falls below
   `squeezeZ` (-1.0), a latch arms the setup. The latch disarms when the
   z-score rises above +0.5, so a stale squeeze cannot trigger a late entry.
2. **Release with direction.** Entry needs a bar close crossing above the
   upper band *while armed*, plus ADX(14) above `adxMin` (25) and
   +DI above -DI. Breakouts without directional strength are skipped.
3. **Fee-aware risk.** Fixed 10,000 USDT notional per trade (1% of the
   sample account), stop 2.5 ATR from entry, 2R target, stop trailed to
   breakeven after 1R, 240-bar time stop, and a 60-bar cooldown after any
   losing close (`risk.cooldown`). The cooldown is the point: in the sample
   run, fees were the difference between gross and net, so the strategy
   refuses to re-enter immediately after paying for a loss.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars, last price.
- The document is instrument-agnostic: retarget the single instrument ref
  and candle series to run it elsewhere.

## Reproduce the reported figures

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Engine 1.0.1),
.NET SDK 10.0.100. Data is the repository's seeded synthetic sample catalog
(5,000 one-minute bars, seed 7, start price 50,000), generated with:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/vidori102012-hue-squeeze-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/vidori102012-hue-squeeze-release/backtest.json --output ./reports
```

Starting balances: 1,000,000 USDT + 10 BTC on the SIM cash venue; the
engine's default simulated fee/slippage model applies. No parameter
overrides: the defaults in `strategy.json` are the reported run.

## Result (synthetic sample data — not a performance claim)

From `result.json` / the backtest summary, 2025-01-01 to 2025-01-04,
5,000 bars:

| Figure | Value |
| --- | --- |
| Orders | 36 |
| Positions (closed / open) | 12 / 0 |
| Win rate | 41.7% (5 winners, 7 losers) |
| Final USDT balance | 1,000,033.64737407 |
| Net PnL | +33.64737407 USDT |
| Fees paid | 240.32938733 USDT |
| Max drawdown | 182.62421774 USDT |
| Profit factor | 1.13 |

Honesty notes: this is seeded synthetic data, so the sign of the PnL says
nothing about live markets. Defaults were picked after a small sensitivity
check on the same sample (stricter squeeze/ADX settings traded less and
lost less; looser settings paid more fees than they earned). The robust
observation is the fee share: gross edge was thin and fees decided the
outcome, which is why the cooldown and the ADX gate exist.

## AI disclosure

This strategy document, its README and the reported run were prepared with
an AI assistant (Muse) and executed on the author's machine; every figure
above comes from that actual run and reproduces with the commands given.
