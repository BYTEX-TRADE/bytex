# ADX width breakout

Original community strategy for the Bytex Open-Source Trading Engine
Hackathon (community strategy track). Long only, one position at a time,
document format version 2 — no C# needed.

## Idea

Most Donchian breakouts fail because they fire in directionless chop or on a
single wide bar that immediately mean-reverts. This strategy only buys a
breakout when three independent witnesses agree on the same bar close:

1. **Price**: the close crosses above the prior 30-bar Donchian upper band
   (current bar excluded, so the bar must actually break the channel).
2. **Trend**: ADX(14) is above 20, +DI is above −DI, and the close is above
   EMA(50) — a directional trend, pointing up, with price on the right side
   of the slow average.
3. **Volatility expansion**: the Bollinger(20, 2) width z-score over its own
   last 50 bars is above zero, i.e. the bands are wider than their recent
   norm and still expanding into the break, not contracting after it.

## Market and input

- Instrument in the document: `bx-market:v2/SIM/BTCUSDT` (retarget the one
  `marketKey` to run it elsewhere).
- Input: 1-minute last-price candles, evaluated on bar close.
- Warm-up is dominated by EMA(50) and the 50-bar width z-score; expect the
  first possible entry after roughly 70 bars.

## Entry and exit

- **Entry**: market buy when all three witnesses above are true on a bar
  close and no position is open (`onlyWhenFlat`). A 48-bar cooldown after a
  losing close blocks revenge re-entries into the same failed break.
- **Sizing**: risk-percent, 0.75% of balance risked to the stop
  (`riskPct` parameter).
- **Stop**: anchored at the Bollinger middle band minus 1×ATR(14) — the
  breakout is wrong once price falls back through the band middle with an
  ATR of room.
- **Target**: 2.5R. **Trail**: stop moves to breakeven after +1R.
- **Time stop**: 240 bars, so a break that goes nowhere is recycled.

## Parameters

| Parameter | Default | Meaning |
|---|---|---|
| `channelPeriod` | 30 | Donchian lookback, current bar excluded |
| `adxPeriod` | 14 | ADX / DI period |
| `adxFloor` | 20 | Minimum ADX for a directional trend |
| `trendEma` | 50 | Slow trend EMA |
| `widthLookback` | 50 | Bars in the Bollinger-width z-score |
| `riskPct` | 0.75 | Percent of balance risked per trade |

## Reproduce

From the repository root, with the engine at commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8` (main, 2026-12-22):

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/NarkoSu-bit-adx-width-breakout/strategy.json

# 2. Generate the deterministic synthetic catalog (20,000 1-minute bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 3. Backtest: SIM venue, cash account, 1,000,000 USDT + 10 BTC,
#    fees/fills are the simulated venue defaults of the sample catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/NarkoSu-bit-adx-width-breakout/backtest.json \
  --output ./reports
```

The run writes `reports/<run-id>/result.json`; the copy from the run below
is included next to this README as `result.json`.

## Reported run

Run by the author on 2026-12-25 with the .NET 10 SDK (10.0.405) at engine
commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`:

- `documents validate`: `ADX width breakout: valid (0 warnings)`.
- Backtest period 2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z,
  20,000 iterations (deterministic synthetic sample catalog).
- Orders: 256. Fills: 4,254. Positions: 82 (81 closed, 1 open),
  win rate 49.4% (40 winners, 41 losers).
- USDT account: start 1,000,000.00, end 1,023,181.36701832,
  PnL 89,060.88070474 (8.91%), fees 169,379.98610149,
  maximum drawdown 39,887.57159348 (3.59%), Sharpe 7.38,
  profit factor 1.46.
- BTC account: start 10.00, end 10.695954.

These are simulated results on generated data with simulated fills; they
are evidence the document runs end to end, not a performance claim.

## Disclosure

Drafted with AI assistance. Every number in the final submission comes from
an actual engine run by the account owner; nothing is estimated.
