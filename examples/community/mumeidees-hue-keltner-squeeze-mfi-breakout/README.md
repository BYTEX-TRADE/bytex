# Keltner Squeeze MFI Breakout

An original three-phase V2 strategy document combining **Bollinger-inside-Keltner volatility compression** with a **previous-bar-excluded Donchian breakout**, gated by **volume-weighted Money Flow Index (MFI)** participation and **ADX directional dominance (`+DI > -DI`)**, and managed with an **ATR-buffered structural stop**, **2.5R target**, **breakeven trail after 1R**, and a **90-bar time stop**.

## Trading thesis

Breakout strategies suffer heavy whipsaw and fee drag when trading every range expansion inside noisy chop. This strategy splits entry into a deterministic **three-phase state machine**:

1. **Phase 1 — `arming` (Volatility compression):** Waits until the 20-bar Bollinger Bands (`2.0σ`) contract strictly inside the 20-bar Keltner Channel (`1.5 × ATR(14)`) for at least `3` consecutive bars (`cond.holdFor`), signalling volatility compression. Once satisfied, transitions `arming -> armed`.
2. **Phase 2 — `armed` (Confirmed upside release):** While armed, waits for all four conditions simultaneously on a bar close:
   - `bars:close` crosses above the 15-bar Donchian upper band (`excludeCurrent: true`, so the breakout is measured strictly against prior bars);
   - `MFI(14) > 52` (confirms real volume-weighted buying participation);
   - `MFI(14) < 85` (avoids chasing climactic overbought exhaustion);
   - `ADX(14) +DI > -DI` (directional buyers dominate sellers).
   - **Invalidation reset:** If `bars:close` crosses below `kc:lower` while armed before an upside breakout triggers, the setup expires and transitions `armed -> arming`.
   - When all entry conditions fire, submits a fixed-size market buy (`0.25 BTC`, `onlyWhenFlat: true`) and transitions `armed -> manage` on `buy:filled`.
3. **Phase 3 — `manage` (Structured risk & exit):** `risk.exit` protects the position with:
   - **Initial stop:** anchored at `kc:middle - 1.5 × ATR(14)`;
   - **Profit target:** `2.5R`;
   - **Trailing stop:** moves to breakeven (`0R`) once unrealized profit reaches `1.0R`;
   - **Time stop:** closes the position after `90` bars if neither stop nor target is hit.
   - Transitions `manage -> arming` on `protect:closed`.

## Market, dataset & assumptions

- **Engine commit:** `0cc833d` (BYTEX Engine `1.0.1`, `.NET 10.0.405`)
- **Instrument & series:** `bx-market:v2/SIM/BTCUSDT`, 1-minute `last/provider` bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** Deterministic 5,000-bar synthetic BTCUSDT archive (`2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`) generated directly by `Bytex.Examples`'s built-in `write-sample-catalog` command (`TestData.RandomWalkBars`, deterministic built-in seed, start price `50000 USDT`) — zero external downloads required.
- **Venue & starting balances:** `SIM` cash account, `1,000,000 USDT` and `10 BTC`, default BYTEX simulated book depth (`barVolumeShare = 0.10`, partial fills enabled) and taker fees.

## Exact reproduction commands

Run from the repository root:

```sh
# 1. Generate the deterministic 5,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the V2 strategy document against the catalog (expects: valid, 0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/mumeidees-hue-keltner-squeeze-mfi-breakout/strategy.json \
  --catalog ./catalog

# 3. Run the backtest and write ./reports/keltner-squeeze-mfi-breakout/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/mumeidees-hue-keltner-squeeze-mfi-breakout/backtest.json \
  --output ./reports
```

## Verified figures (`result.json`)

All figures below come directly from the committed `result.json` (verified identical across two independent runs on `.NET 10.0.405`, macOS arm64):

| Metric | Value | Units |
| --- | ---: | --- |
| Bars processed (`iterations`) | `5,000` | 1m bars |
| Total orders (`totalOrders`) | `129` | orders |
| Total fills (`fills.Count`) | `90` (`14` volume-bounded partial fills) | fills |
| Positions (`totalPositions` / `closedPositions` / `openPositions`) | `38` / `38` / `0` | positions |
| Win rate (`winners` / `losers`) | `34.21%` (`13` / `25`) | percent |
| Average winner / average loser | `+70.81` / `-52.90` | USDT |
| Starting balance | `1,000,000.00` USDT, `10.00` BTC | USDT / BTC |
| Ending balance | `999,598.06643935` USDT, `10.00` BTC | USDT / BTC |
| Realized PnL (net of commissions) | `-401.93356065` | USDT |
| Total commissions | `1,014.73189417` | USDT |
| Gross PnL before commissions | `+612.79833352` | USDT |
| Max drawdown | `518.91444101` (`0.0519%`) | USDT |
| Profit factor | `0.6961` | ratio |

### Honest interpretation

On a zero-drift synthetic random walk (`TestData.RandomWalkBars`), no causal strategy has persistent statistical alpha after `0.10%` per-side taker fees; expecting positive net returns on synthetic random-walk bars would signal look-ahead bias or overfitting. Compared to the built-in `backtest-ema-cross` baseline on the exact same 5,000-bar dataset (`-2,966.38 USDT` net PnL, `4,544.11 USDT` fees, `3,103.48 USDT` max drawdown, `22.1%` win rate), the volatility-squeeze + MFI/DI gate reduces trade count by 56% (`38` vs `86` positions), cuts commission drag by 78%, improves win/loss payoff asymmetry (`1.34×`), and caps max drawdown at `518.91 USDT` (`0.052%`).
