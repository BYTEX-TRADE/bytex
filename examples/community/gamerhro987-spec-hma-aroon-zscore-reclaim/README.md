# HMA Aroon Z-Score Reclaim

An original long-only V2 strategy document that enters statistically stretched pullbacks (`Z-Score <= -1.5` and `CMO <= -15`) exclusively while structural trend health is confirmed by a rising Hull Moving Average (`HMA(55)` positive slope) and bullish `Aroon(25)` dominance (`Aroon Up > Aroon Down`), with ATR-scaled exits, trailing stops, and post-loss cooldown.

## Trading Idea

- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Structural Trend Regime Gate:**
  - `Slope(HMA(55), lookback=5) > 0` (`ind.hma` -> `ind.slope`): ensures the low-lag Hull Moving Average is actively sloping upward.
  - `Aroon(25).up > Aroon(25).down` (`ind.aroon`): confirms recent highs are fresher than recent lows.
- **Statistical Mean-Reversion Trigger (all conditions on bar close):**
  - `ZScore(close, 30) <= -1.5` (`ind.zscore`): price is at least 1.5 standard deviations below its 30-bar rolling mean.
  - `CMO(14) <= -15` (`ind.cmo`): Chande Momentum Oscillator confirms short-term downward exhaustion.
  - `risk.cooldown(bars=40, afterAnyClose=false)`: blocks re-entry for 40 bars after any losing trade.
- **Position Sizing & Risk Rules:**
  - `act.order`: market buy (`onlyWhenFlat: true`), `percentOfBalance: 12%` per trade.
  - `risk.exit` wired to `atr(14)`:
    - **Initial stop:** `1.8 × ATR(14)` below entry fill price.
    - **Take profit:** `2.2R` above entry fill price.
    - **Trailing stop:** activates after `1.0R` in profit and trails `1.2 × ATR(14)` behind bar close.
    - **Time stop:** exits after `240` bars (4 hours) if neither stop nor target is hit.

## Reproduce

Tested on Engine commit `0cc833d`, Windows 10 x64, `.NET SDK 10.0.405`.

1. Generate the deterministic synthetic sample catalog (20,000 1-minute bars, built-in seed 7):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

2. Validate the V2 strategy document against the catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gamerhro987-spec-hma-aroon-zscore-reclaim/strategy.json --catalog ./catalog
```

Expected output: `HMA Aroon Z-Score Reclaim: valid (0 warnings)`.

3. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gamerhro987-spec-hma-aroon-zscore-reclaim/backtest.json --output ./reports
```

## Key Figures to Verify (`result.json`)

All monetary figures are in **USDT** (starting balance: `100,000.00 USDT`, `0 BTC`):

| Metric | Value |
|---|---|
| Period | `2025-01-01T00:01:00Z` → `2025-01-14T21:20:00Z` (20,000 bars) |
| Orders | `78` |
| Positions | `26` (`26` closed, `0` open at end) |
| Win rate | `34.6%` (`9` winners / `17` losers) |
| Ending USDT balance | `99,596.04327004 USDT` (`0.000000 BTC`) |
| Net PnL (after fees) | `-403.95672996 USDT` (`-0.40%`; gross PnL before fees: `+219.09 USDT`) |
| Total fees | `623.04189034 USDT` |
| Max drawdown | `420.47360189 USDT` (`0.42%`) |

*(Note: selective entry gating keeps total turnover low — 26 round-trip trades over 20,000 bars — with positive gross edge (`+219.09 USDT`) and tightly controlled `0.42%` max drawdown.)*
