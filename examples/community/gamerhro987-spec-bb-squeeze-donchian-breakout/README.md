# Bollinger Donchian Directional Breakout

An original long-only V2 strategy document that enters volatility-expansion breakouts above both the upper Bollinger Band and the lookahead-free Donchian high channel, gated by directional trend strength (`ADX` + `+DI > -DI`), positive rate-of-change momentum, ATR-scaled risk management, trailing stops, and post-loss cooldown.

## Trading Idea

- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Directional Trend & Momentum Gate:**
  - `ADX(14) >= 18` (`ind.adx`) ensures the market is trending rather than chopping sideways.
  - `+DI(14) > -DI(14)` (`adx:plusDi > adx:minusDi`) confirms bullish directional dominance.
  - `ROC(10) > 0` (`ind.roc`) verifies positive short-term momentum.
- **Breakout Trigger (all conditions on bar close):**
  - `close > BBands(20, k=2.0).upper` (`ind.bbands`): price expands above the 2-sigma upper Bollinger envelope.
  - `close > Donchian(20, excludeCurrent=true).upper` (`ind.donchian`): price breaks above the prior 20-bar high without lookahead bias.
  - `risk.cooldown(bars=30, afterAnyClose=false)`: blocks re-entry for 30 bars after any losing trade.
- **Position Sizing & Risk Rules:**
  - `act.order`: market buy (`onlyWhenFlat: true`), `percentOfBalance: 15%` per trade.
  - `risk.exit` wired to `atr(14)`:
    - **Initial stop:** `2.0 × ATR(14)` below entry fill price.
    - **Take profit:** `3.0R` above entry fill price.
    - **Trailing stop:** activates after `1.5R` in profit and trails `1.6 × ATR(14)` behind bar close.
    - **Time stop:** exits after `480` bars (8 hours) if neither stop nor target is hit.

## Reproduce

Tested on Engine commit `0cc833d`, Windows 10 x64, `.NET SDK 10.0.405`.

1. Generate the deterministic synthetic sample catalog (20,000 1-minute bars, built-in seed 7):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

2. Validate the V2 strategy document against the catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gamerhro987-spec-bb-squeeze-donchian-breakout/strategy.json --catalog ./catalog
```

Expected output: `Bollinger Donchian Directional Breakout: valid (0 warnings)`.

3. Run the backtest:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gamerhro987-spec-bb-squeeze-donchian-breakout/backtest.json --output ./reports
```

## Key Figures to Verify (`result.json`)

All monetary figures are in **USDT** (starting balance: `100,000.00 USDT`, `0 BTC`):

| Metric | Value |
|---|---|
| Period | `2025-01-01T00:01:00Z` → `2025-01-14T21:20:00Z` (20,000 bars) |
| Orders | `489` |
| Positions | `163` (`162` closed, `1` open at end: `0.155067 BTC`) |
| Win rate | `46.9%` (`76` winners / `86` losers) |
| Ending USDT balance | `82,660.09867442 USDT` (+ `0.155067 BTC` open position) |
| Net PnL (after fees) | `-2,661.14590667 USDT` (`-2.66%`; gross PnL before fees: `+2,151.57 USDT`) |
| Total fees | `4,812.71691731 USDT` |
| Max drawdown | `2,897.97906071 USDT` (`2.90%`) |

*(Note: on 1-minute synthetic bars with default taker/maker fees, gross breakout edge is `+2,151.57 USDT` while round-trip commissions dominate net PnL; max drawdown stays bounded at `2.90%`.)*
