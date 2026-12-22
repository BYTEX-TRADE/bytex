# Volatility breakout with ATR filter and trailing stop

A trend-following breakout for 1-minute BTCUSDT bars (SIM venue in the
submitted backtest). It is the opposite regime bet from a quiet-market
mean-reversion entry: it only trades when the market is already moving.

## Idea

- **Entry:** the close crosses above the prior 240-bar Donchian upper channel
  (`excludeCurrent`, so the breakout bar itself is not in the channel).
- **Volatility filter:** ATR(14) must be rising over a 50-bar lookback
  (percent slope above zero), so a quiet drift through the channel is skipped.
- **Trend filter:** ADX(14) above 25 with +DI above -DI.
- **Exit:** stop 2 ATR below the fill, target 3R, and an ATR trailing stop
  2.5 ATR behind the close that starts after the trade is 1R in profit and
  never loosens. A 1440-bar time stop and a 240-bar post-loss cooldown bound
  the trade.
- **Sizing:** fixed 0.1 BTC, capped at 10% of balance.

## Reproduce

Engine commit: `1aa9c57` (Release BYTEX Engine 1.0.1), .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS.

The backtest uses the Engine's generated sample catalog: 20,000 synthetic
1-minute bars for `SIM/BTCUSDT` written by the examples program. It is
synthetic random-walk data, so the figures below evidence that the document
runs and trades as described, not that the strategy is profitable.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/putra-123-beep-volatility-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/putra-123-beep-volatility-breakout/backtest.json --output ./reports
```

`documents validate` reports: valid (0 warnings).

## Reported figures (result.json)

Period 2025-01-01T00:01Z to 2025-01-14T21:20Z, starting balances
1,000,000 USDT and 10 BTC, simulated venue fees as configured by the sample
catalog.

- Orders 114, fills 76, positions 38 (38 closed, 0 open)
- Win rate 28.9% (11 winners, 27 losers)
- USDT end 999,551.760856, PnL -448.239144 (-0.04%), fees 537.023144 USDT
- Max drawdown 525.077686 USDT (0.05%), profit factor 0.32

The negative result on synthetic data is reported as-is: fees on 38 round
trips exceed the gross edge a random walk offers a breakout rule.

Correction after review: the first submission wired the volatility gate to
raw ATR (`atr:value > 0`) while the slope node (`ind.slope`, 50-bar percent
lookback over ATR) was calculated but never drove the entry. The gate now
reads `atrSlow:value > 0` — a positive 50-bar ATR slope, as documented
above — and the figures and `result.json` here are from re-running the
backtest with that graph (156 orders / 52 positions before, 114 / 38 now).
