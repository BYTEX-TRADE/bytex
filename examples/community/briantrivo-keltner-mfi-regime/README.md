# Keltner MFI Pullback Regime (`briantrivo-keltner-mfi-regime`)

A long-only multi-factor pullback strategy implemented as a pure `Bytex.Documents` v2 strategy graph (`strategy.json`).

## Trading Idea

Trend-following strategies often get whipsawed during consolidations, while raw channel-reversion entries buy into downtrends. This strategy gates pullback entries behind an intermediate trend regime and volume-weighted money flow confirmation, then hands every filled position to `risk.exit` for ATR-scaled protection and automated trailing:

- **Market & Timeframe:** Spot `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Bull Regime Gate:** `ind.keltner` (`period=20`, `k=1.0`, `atrPeriod=14`) middle EMA (`EMA(20)`) must sit strictly above the slow trend EMA `ind.ema(89)`.
- **Pullback Reclaim Entry:** On bar close (`confirm: "barClose"`), `bars:close` must cross strictly above the lower Keltner band (`kc:lower`).
- **Volume-Weighted Confirmation:** `ind.mfi(14)` must be above `35`, filtering out capitulation pullbacks with weak buying flow.
- **Cooldown:** `risk.cooldown(5, afterAnyClose=true)` enforces a 5-bar pause after each closed trade.
- **Position Sizing & Risk Rules:**
  - Opens `0.5 BTC` market orders (`onlyWhenFlat: true`) during the `entry` phase.
  - Transitions on `buy:filled` to `manage` phase; transitions back on `protect:closed`.
  - `risk.exit` places a stop anchored at `kc:lower - 1.5 * ATR(14)`, sets a `2.0R` take-profit target, trails the stop to breakeven after `1.0R`, and enforces a `120`-bar time stop.

## Files

- `strategy.json` — Engine v2 strategy document graph
- `backtest.json` — Reproducible CLI backtest configuration
- `result.json` — Engine JSON output produced from the configuration below
- `README.md` — Strategy description, reproduction steps, and verified results

## Reproduction

Tested against upstream commit `a0e400c` on `.NET 10.0.405` using the Engine's deterministic random-walk bar generator (`seed=7`, `startPrice=50000`, `bars=5000` one-minute bars spanning `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` and `10 BTC`, default simulated maker/taker commissions).

From the repository root:

```sh
# 1. Generate the deterministic 5,000-bar synthetic catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/briantrivo-keltner-mfi-regime/strategy.json --catalog ./catalog

# 3. Run the backtest and generate ./reports/briantrivo-keltner-mfi-regime/result.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/briantrivo-keltner-mfi-regime/backtest.json --output ./reports
```

## Verified Results (`result.json` & `fills.csv`)

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations (1m bars) | `5,000` | bars |
| Orders submitted | `61` | orders |
| Fill executions (`fills.csv`) | `58` | fills |
| Positions (closed / open) | `20` (`20` / `0`) | positions |
| Win rate (`9` winners / `11` losers) | `45.0%` | % |
| Starting balance (`USDT` / `BTC`) | `1,000,000.00` / `10.000000` | `USDT` / `BTC` |
| Ending balance (`USDT` / `BTC`) | `999,475.04527161` / `10.000000` | `USDT` / `BTC` |
| Realized PnL | `-524.95472839` (`-0.0525%`) | `USDT` |
| Total commissions | `1,071.00017543` | `USDT` |
| Max drawdown | `811.75195000` (`0.0812%`) | `USDT` |
