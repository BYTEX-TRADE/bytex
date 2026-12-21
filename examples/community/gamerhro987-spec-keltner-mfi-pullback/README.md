# Keltner MFI Trend Pullback

An original long-only V2 strategy document that enters volatility-adaptive pullbacks inside a confirmed macro uptrend, with volume-weighted exhaustion confirmation, ATR-scaled risk management, trailing stops, and post-loss cooldown.

## Trading Idea

- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Macro Trend Regime Gate:**
  - `close > EMA(200)` (`ind.ema`) ensures entries occur only during a broader uptrend.
  - `ADX(14) >= 15` (`ind.adx`) filters out flat, low-directionality chop.
- **Entry Trigger (all conditions on bar close):**
  - `close <= Keltner(20, k=1.0, atrPeriod=14).lower` (`ind.keltner`): price has pulled back at least 1.0 ATR below the 20-bar EMA.
  - `MFI(14) <= 45` (`ind.mfi`): volume-weighted Money Flow Index confirms short-term selling pressure is stretched.
  - `risk.cooldown(bars=45, afterAnyClose=false)`: blocks re-entry for 45 bars after any losing trade.
- **Position Sizing & Risk Rules:**
  - `act.order`: market buy (`onlyWhenFlat: true`), `percentOfBalance: 15%` per trade.
  - `risk.exit` wired to `atr(14)`:
    - **Initial stop:** `2.0 × ATR(14)` below entry fill price.
    - **Take profit:** `2.5R` above entry fill price.
    - **Trailing stop:** activates after `1.2R` in profit and trails `1.5 × ATR(14)` behind bar close.
    - **Time stop:** exits after `360` bars (6 hours) if neither stop nor target is hit.

## Reproduce

Tested on Engine commit `9a6856b`, Windows 10 x64, `.NET SDK 10.0.405`.

1. Generate the deterministic synthetic sample catalog (20,000 1-minute bars, built-in seed 7):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

2. Validate the V2 strategy document against the catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gamerhro987-spec-keltner-mfi-pullback/strategy.json --catalog ./catalog
```

Expected output: `Keltner MFI Trend Pullback: valid (0 warnings)`.

3. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gamerhro987-spec-keltner-mfi-pullback/backtest.json --output ./reports
```

## Key Figures to Verify (`result.json`)

All monetary figures are in **USDT** (starting balance: `100,000.00 USDT`, `0 BTC`):

| Metric | Value |
|---|---|
| Period | `2025-01-01T00:01:00Z` → `2025-01-14T21:20:00Z` (20,000 bars) |
| Orders | `294` |
| Positions | `98` (`97` closed, `1` open at end: `0.156139 BTC`) |
| Win rate | `41.2%` (`40` winners / `57` losers) |
| Ending USDT balance | `83,390.76402956 USDT` (+ `0.156139 BTC` open position) |
| Net PnL (after fees) | `-1,829.00424897 USDT` (`-1.83%`; gross PnL before fees: `+1,068.51 USDT`) |
| Total fees | `2,897.51774132 USDT` |
| Max drawdown | `1,912.93678114 USDT` (`1.91%`) |

*(Note: on 1-minute bars with default taker/maker fees, gross edge is positive (`+1,068.51 USDT`) while fees dominate net PnL; max drawdown stays tightly bounded at `1.91%`.)*
