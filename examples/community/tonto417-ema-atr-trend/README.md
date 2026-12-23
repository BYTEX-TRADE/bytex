# EMA Trend Filter with ATR Protective Exit

## Trading Idea
Enters a long position when a short-period EMA crosses above a medium-period EMA while price closes above a longer baseline EMA, then manages risk with an ATR-scaled stop and an R-multiple target.

## Market & Timeframe
- **Instrument:** `bx-market:v2/SIM/BTCUSDT`
- **Candle series:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars, `2025-01-01T00:01:00.0000000Z` to `2025-01-01T16:40:00.0000000Z`, 1,000 bars)

## Entry, Exit, Sizing & Risk Rules
- **Entry (`entry` phase):** `fastEma` (period 8) crosses above `slowEma` (period 24) (`cond.cross`, `direction: "above"`) while `bars:close` is greater than `baseEma` (period 50) (`cond.compare`, `op: "gt"`).
- **Position sizing:** Fixed `0.25 BTC` (`onlyWhenFlat: true`).
- **Exit & risk (`manage` phase):** `risk.exit` places an entry-anchored stop at `1.5 × ATR(14)` below entry and a target at `2.0R` (`targetR: 2.0`, `unit: "r"`).

## How to Reproduce
1. Generate the sample catalog (1,000 1-minute bars on `/tmp/bytex-catalog`):
   ```sh
   dotnet examples/Bytex.Examples/bin/Debug/net10.0/Bytex.Examples.dll write-sample-catalog /tmp/bytex-catalog 1000
