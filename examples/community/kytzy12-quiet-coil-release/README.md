# Quiet coil release (kytzy12)

A long-only volatility-contraction strategy as an Engine v2 JSON document.
The idea: most breakouts out of an already-wide range are late. This strategy
only buys a close above the upper Bollinger band while the band width is
still narrow — the coil has not unwound yet — and only when money flow
confirms that volume is actually behind the move.

## Rules

- **Market / timeframe:** BTCUSDT spot, 1-minute bars (SIM in the backtest
  below; the document itself is venue-agnostic).
- **Coil:** Bollinger Bands (20, 2σ) width `(upper − lower) / middle` below
  `0.002` (0.2% of the middle band).
- **Trigger:** close above the upper band while still coiled.
- **Confirmation:** Money Flow Index (14) above 55, so the breakout bar's
  volume-weighted flow agrees with the direction.
- **Sizing:** fixed 0.25 BTC, one position at a time (`onlyWhenFlat`), no
  averaging down.
- **Risk exits (`risk.exit`):** stop 1.5× ATR(14) below the entry, target
  2R, stop trailed to breakeven after 1R, and a 240-bar time stop so a
  release that goes nowhere is closed instead of held.

All thresholds are document parameters (`bbPeriod`, `bbK`, `maxWidth`,
`mfiPeriod`, `mfiFloor`, `stopAtr`, `size`).

## Backtest evidence

Data is the engine's own deterministic sample catalog — synthetic random-walk
minute bars, not market data — so this is a reproducibility check, not a
profitability claim. Honest headline: **it loses on this data**
(−1,723.18 USDT, −0.17%), and commissions (1,753.33 USDT) are larger than
the whole loss, which is what 50 round trips on 1-minute synthetic bars
costs. The submission is the working document, its validation and a result
a reviewer can reproduce figure-for-figure.

Engine commit `0cc833d`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS.
Starting balances 1,000,000 USDT + 10 BTC, cash account, engine default
fees/fills for the SIM venue, no parameter overrides.

| Figure | Value |
|---|---|
| Period | 2025-01-01T00:01Z → 2025-01-14T21:20Z (20,000 bars) |
| Orders / positions | 150 / 50 (50 closed, 0 open) |
| Win rate | 28.0% (14 winners, 36 losers) |
| Final USDT balance | 998,276.82 (from 1,000,000.00) |
| Net PnL | −1,723.18 USDT (−0.17%) |
| Commissions | 1,753.33 USDT |
| Max drawdown | 1,729.28 USDT (0.17%) |
| Profit factor | 0.26 |

`result.json` in this directory is the engine's own output from the run
below.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kytzy12-quiet-coil-release/strategy.json --catalog ./catalog
# Quiet coil release: valid (0 warnings)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kytzy12-quiet-coil-release/backtest.json --output ./reports
```

The backtest writes `reports/kytzy12-quiet-coil-release/result.json`; its
summary figures match the table above.

AI assistance was used to write the document and this README; validation
and the backtest were run for real and the numbers are the engine's output.
