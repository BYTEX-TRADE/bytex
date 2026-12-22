# Inventory-Skew Volatility-Scaled Mean Reversion (`manmohan63-inventory-skew-reversion`)

A deterministic C# community strategy for BYTEX Engine (`1.0.1`, commit `0cc833d`) adapting the **Avellaneda–Stoikov (2008)** inventory-skew indifference price and order-flow toxicity retreat model to bar-level spot/perpetual mean reversion, using exact `decimal` arithmetic throughout (zero `double`/`float` on prices, sizes, volatility, or PnL).

## Trading Hypothesis & Mathematical Formulation

Passive mean-reversion strategies suffer two failure modes: (1) accumulating unhedged directional inventory during persistent trends, and (2) entering directly into informed selling/buying sweeps ("toxic flow"). This strategy addresses both via four coupled mechanisms:

1. **Order-Flow Closing Pressure ($\Phi_t \in [-1, 1]$):**
   Over a rolling `flowPressurePeriod` (`14`) bar window, each bar's volume is weighted by its close location:
   $$\Phi_t = \frac{\sum_{i} \frac{2 C_i - H_i - L_i}{H_i - L_i} \cdot V_i}{\sum_{i} V_i}$$
   Zero-range bars contribute `0` signed volume; zero-volume windows evaluate to `0`.

2. **Avellaneda–Stoikov Skewed Reservation Price ($r_t$):**
   From `BollingerBands(60, 2.0)` we extract fair anchor $s_t = \text{Middle}_t$ and realized standard deviation $\sigma_t = (\text{Upper}_t - \text{Lower}_t) / (2k)$. Given signed lot inventory $q_t = \text{NetPosition}_t / \text{BaseTradeSize}$ and risk aversion $\gamma = 0.35$:
   $$r_t = \left(s_t + \alpha_{\text{flow}} \cdot \Phi_t \cdot \text{ATR}_t\right) - q_t \cdot \gamma \cdot \sigma_t$$
   When long ($q_t > 0$), $r_t$ shifts downward—making profit-taking exits tighter and further long scale-ins stricter.

3. **Fee-Aware Entry Band & Asymmetric Toxic-Flow Retreat:**
   $$\delta_t = \max\left(1.75\,\sigma_t + 0.50\,\text{ATR}_t,\; \text{MinEdgeFraction} \cdot C_t\right)$$
   - `MinEdgeFraction = 0.0050` (`50 bps`) ensures every entry requires at least `2.5x` the `20 bps` round-trip venue fee (`0.10%` maker/taker).
   - When $|\Phi_t| > 0.45$, an asymmetric toxicity buffer up to `2.0 * ATR` widens the vulnerable side (`longTrigger` when $\Phi_t < -0.45$; `shortTrigger` when $\Phi_t > +0.45$).
   - Entries align with the slow macro anchor `EMA(180)` (`Middle >= EMA(180)` for longs; `<` for shorts).

4. **Inverse-Volatility Sizing & Layered Risk Controls:**
   - Each lot scales inversely with realized bar volatility `ATR / Close` relative to `targetAtrPct = 0.0015` (`15 bps`), clamped to `[0.10, 0.50] BTC`.
   - Cumulative inventory is capped at `maxInventoryLots = 3.0` (`1.50 BTC`), with a `15`-bar scale-in cooldown.
   - Open positions enforce an inventory-skewed profit target, a `10 * ATR` hard stop-loss, a `360`-bar max-hold time stop, a strategy-level `25,000 USDT` drawdown cooldown brake, and Engine-level `OrderPolicy` limits (`maxExposure: 35%`, `maxLossPerPeriod: 25000 USDT`, `maxWorkingOrdersPerInstrument: 4`).

## Market, Timeframe & Reproducible Dataset

- **Market:** `bx-market:v2/SIM/BTCUSDT` (Cash account, Netting OMS, `0.10%` maker / `0.10%` taker fees, `ohlcPath` bar execution)
- **Series:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (`5,000` 1-minute bars, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`)
- **Dataset Generator:** Built-in deterministic generator `Bytex.Examples` (`TestData.RandomWalkBars`, `seed = 7`, `startPrice = 50000`, `count = 5000`)
- **Starting Balances:** `1,000,000 USDT`, `10 BTC`

## Build & Reproduce

Run all commands from the repository root (`BYTEX Engine 1.0.1`, commit `0cc833d`, `.NET 10.0.405`):

```sh
# 1. Build the strategy plugin into ./plugins
dotnet build examples/community/manmohan63-inventory-skew-reversion/InventorySkewMeanReversion.csproj -c Release -o ./plugins

# 2. Generate the deterministic 5,000-bar sample catalog (seed = 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. Execute the backtest through the BYTEX CLI
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/manmohan63-inventory-skew-reversion/backtest.json \
  --output ./reports
```

The engine writes `reports/manmohan63-inventory-skew-reversion/result.json`, matching the committed [result.json](result.json).

## Verified Backtest Figures (`result.json`)

| Metric | Value | Units / Notes |
| --- | ---: | --- |
| Iterations | `5,000` | 1-minute bars (`2.32s` runtime) |
| Total Orders | `14` | Zero `OrderPolicy` denials, `0` faulted strategies |
| Closed Positions | `7` | `4` winners / `3` losers (`57.1%` win rate), `0` open |
| Avg Position Duration | `01:55:42.86` | `6,942.86` seconds |
| Starting Account Value (USDT) | `1,000,000.00` | Plus `10.00 BTC` base inventory (unchanged at end) |
| Ending Account Value (USDT) | `999,256.62` | Exact: `999256.62411243 USDT` |
| Net Realized PnL (USDT) | `-743.38` | `-0.07%` (includes `363.84 USDT` round-trip fees at `0.10%`/side) |
| Maximum Drawdown (USDT) | `1,062.49` | `0.11%` peak-to-trough (`1062.49426598 USDT`) |

*Note on synthetic random-walk benchmark:* `TestData.RandomWalkBars(seed: 7)` is a synthetic drifted random walk with `20 bps` round-trip commissions (`0.10%` per fill). On a pure memoryless random walk, no causal mean-reversion rule has positive expectation after `20 bps` fees; the verification confirms strict risk containment (`0.11%` max drawdown, `57.1%` win rate, zero policy denials, and full position flattening on stop).
