# Squeeze-Release Trend Rider

An original, deterministic Bytex V2 strategy document (`strategy.json`) combining a multi-bar **Bollinger-inside-Keltner volatility squeeze** with a **bounded release window**, **Donchian breakout**, **ADX trend-strength filter**, **Supertrend regime gate**, **four-layer risk controls**, and **two-phase lifecycle management**.

## Trading Idea

Breakout strategies suffer most from chasing already-extended, choppy moves. This strategy waits for volatility compression first and only enters when directional expansion fires within a bounded window:

1. **Bounded Volatility Compression (`hunt` phase):**
   - `BollingerBands(20, 2.0)` must sit completely inside `KeltnerChannel(20, 1.5, atrPeriod=14)` (`bb:upper < kc:upper` and `bb:lower > kc:lower`).
   - Compression must hold for at least `squeezeBars` (`3`) consecutive closed bars (`cond.holdFor`), which arms a `flow.latch` (`squeezeArmed`, automatically reset on phase entry).
   - A `cond.time.afterBars` expiry node (`squeezeExpiry`, `releaseWindowBars = 15`) resets `squeezeArmed` if no breakout occurs within 15 bars of arming, preventing stale breakouts hours after compression ends.
2. **Directional Breakout & Regime Alignment:**
   - Bar close crosses above the prior `20`-bar `DonchianChannel(20, excludeCurrent=true)` upper band (`cond.cross`, `confirm="barClose"`).
   - `ADX(14) >= 18` confirms active directional movement.
   - `Supertrend(10, 3.0)` direction is positive (`> 0`).
3. **Position Sizing & Pre-Trade Risk Guards:**
   - **Aligned risk-based sizing:** `act.order` uses `riskPercent = 0.15%` sized against `st:lower` (`onlyWhenFlat: true`), matching the protective stop anchor in `risk.exit` (`anchor: "level"`, `stopLevel = st:lower`, `offset = 0 ATR`) so sized risk and stop placement use the same reference level.
   - **Notional exposure cap:** `risk.exposure` caps total notional exposure at `35,000 USDT`, preserving free cash headroom and limiting liquidity impact.
   - **Daily loss cap:** `risk.dailyLoss` halts new entries once realized daily loss reaches `2.0%` of free balance (`unit: "percentOfBalance"`).
   - **Post-exit cooldown & position cap:** `risk.cooldown` enforces a `10`-bar cooldown after any close (`afterAnyClose: true`), and `risk.maxPositions` limits open positions on the instrument to `1`.
4. **Exit & Trade Management (`manage` phase):**
   - Transitions from `hunt` to `manage` on `buy:filled`.
   - `risk.exit` (`anchor: "averageEntry"` so partial fills stay aligned) manages a protective stop at `st:lower`, a `3R` take-profit target, a breakeven trail after `+1R`, and a `180`-bar (`3`-hour) time stop.
   - An explicit trend-reversal exit (`act.close`) closes the position if `Supertrend` flips negative (`< 0`).
   - Returns to `hunt` on `protect:closed` or `trendExit:filled`, resetting `squeezeArmed`.

## Market, Dataset, and Assumptions

- **Base engine commit:** `0cc833dadc17d5e616a2109f1c7f184541184ab8` (BYTEX Engine 1.0.1 / V2 SDK)
- **Market:** `bx-market:v2/SIM/BTCUSDT` (1-minute last-price bars, `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** Built-in deterministic synthetic sample catalog generated from the repository root via `Bytex.Examples`:
  `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000`
  (10,000 minute bars spanning `2025-01-01T00:01:00Z` – `2025-01-07T22:40:00Z`, generated deterministically by `TestData.RandomWalkBars`).
- **Starting balance:** `100,000 USDT` (`Cash` account on `SIM`)
- **Fill & fee assumptions:** Engine `SIM` defaults (`bookDepth` + `partialFills` with `barVolumeShare = 0.10`, default taker commission schedule).
- **Important note on synthetic data:** `write-sample-catalog` produces deterministic synthetic bars so any reviewer can reproduce every figure offline in under a second. The metrics below verify document validity, risk-guard behavior, exact decimal accounting, and bit-for-bit determinism—not live market edge.

## Reproduce the Run

Run all commands from the repository root (`.NET 10 SDK` required):

```sh
# 1. Generate the deterministic 10,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 2. Validate the V2 strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/fatemehnikan-squeeze-release-rider/strategy.json \
  --catalog ./catalog

# 3. Run the backtest configuration
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/fatemehnikan-squeeze-release-rider/backtest.json \
  --output ./reports

# 4. Verify determinism against the submitted result.json (ignoring wall-clock run timestamps)
diff -u \
  <(jq 'del(.runStarted,.runFinished,.elapsedSeconds)' examples/community/fatemehnikan-squeeze-release-rider/result.json) \
  <(jq 'del(.runStarted,.runFinished,.elapsedSeconds)' reports/fatemehnikan-squeeze-release-rider/result.json)
```

## Verification Figures (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Document validation | `valid (0 warnings)` | Checked against `./catalog` |
| Bars processed (`iterations`) | `10,000` | 1-minute bars (`2025-01-01` – `2025-01-07`) |
| Faulted strategies | `0` | — |
| Total orders / fills | `176` orders / `133` fills | Includes `38` volume-bounded partial fills (`barVolumeShare = 0.10`) |
| Positions | `48` total (`47` closed, `1` open) | `22` winners, `25` losers (`46.81%` win rate) |
| Starting balance | `100,000.00` | `USDT` |
| Ending balances | `66,863.97754427` `USDT` + `0.498711` `BTC` | One open long position at end of window |
| Realized PnL (net of fees) | `+1,277.28011056` | `USDT` |
| Unrealized PnL | `+83.85888786` | `USDT` |
| Total PnL / Return | `+1,361.13899842` (`+1.36%`) | `USDT` |
| Total commissions | `2,910.45031282` | `USDT` |
| Max drawdown | `1,125.02279717` (`1.12%`) | `USDT` |
| Average winner / loser | `+213.29` / `-135.22` | `USDT` (`1.58:1` payoff ratio; largest loss `-220.38 USDT`) |
| Engine-reported profit factor / expectancy | `1.39` / `+27.91` | Ratio / `USDT` per closed trade (net realized / 47 = `+27.18 USDT`) |
