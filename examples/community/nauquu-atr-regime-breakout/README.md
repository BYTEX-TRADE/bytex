# ATR-Normalized Regime Breakout (`nauquu`)

- **Author:** `@nauquu` (Discord: `vuqn.`)
- **Track:** Community Strategy (V2 JSON Strategy Document, no C#)
- **Instrument:** `SIM / BTCUSDT` (`1m` synthetic bars generated locally via `write-sample-catalog`)
- **Engine commit:** `3019939` (`.NET SDK 10.0.405`, Ubuntu 24.04)

## Strategy Design
A long-only trend-continuation strategy that separates the breakout trigger from the structural stop anchor and restricts entries to aligned momentum regimes:

1. **Macro regime filter:** Trade only when `Close > EMA(200)` and `EMA(21) > EMA(200)`.
2. **RSI healthy-momentum band:** Require `45 < RSI(14) < 68` to filter out weak stalls and overextended spikes.
3. **Breakout trigger:** Enter long on bar close crossing above the `24`-bar high (`excludeCurrent: true`).
4. **Structural ATR risk sizing & exit ladder:**
   - Position sizing: `0.75%` account risk per trade anchored to the `48`-bar structural low minus `2.0 × ATR(14)`.
   - Profit target: `2.5R`.
   - Trailing protection: Move stop to breakeven at `+1.0R`.
   - Time stop: Close stagnant positions after `360` bars (`6` hours on `1m` bars).

## Files
- `strategy.json` — V2 JSON strategy document
- `backtest.json` — Backtest configuration targeting `./catalog` (`SIM/BTCUSDT` 1m bars)
- `result.json` — Deterministic local backtest summary captured on commit `3019939`
- `README.md` — Strategy design, full reproduction steps, verified metrics, and honest limitations

## Reproduce (from repository root)
The repository `./catalog` directory starts empty. Seed the `5,000`-bar synthetic `SIM/BTCUSDT` 1m catalog first, validate the strategy document, and run the backtest twice to verify deterministic replay:

```bash
# 1. Build the engine
dotnet build

# 2. Seed ./catalog with 5,000 synthetic 1m SIM/BTCUSDT bars
dotnet run --project examples/Bytex.Examples -- write-sample-catalog

# 3. Validate the V2 strategy document (standalone and against the seeded catalog)
bytex documents validate examples/community/nauquu-atr-regime-breakout/strategy.json
bytex documents validate examples/community/nauquu-atr-regime-breakout/strategy.json --catalog ./catalog

# 4. Run the backtest twice consecutively and verify identical output against result.json
bytex backtest examples/community/nauquu-atr-regime-breakout/backtest.json
bytex backtest examples/community/nauquu-atr-regime-breakout/backtest.json