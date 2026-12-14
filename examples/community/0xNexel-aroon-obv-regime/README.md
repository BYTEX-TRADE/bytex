# Aroon-OBV Regime Trend Follower (`0xNexel-aroon-obv-regime`)

An original Schema v2.0 trend-onset and volume-accumulation strategy for Binance Spot `ETHUSDT` on 4-hour bars, verified against BYTEX commit `a0e400c`.

## Trading Idea

Instead of reacting after a dual moving-average crossover has already lagged a move, this strategy detects fresh directional extremes via **Aroon (`ind.aroon`, 20 bars)** and gates entries on two structural confirmations:

1. **Macro trend filter (`ind.ema`, 50 bars):** Price close must sit strictly above the 50-bar EMA so entries align with the broader intermediate trend.
2. **Accumulation confirmation (`ind.obv` -> `ind.slope`, 5 bars):** On-Balance Volume slope must be strictly positive (`> 0`), filtering out low-conviction rallies lacking net positive volume flow.
3. **Fresh regime bounds:** `Aroon Up >= 75` and `Aroon Down <= 35` identifies a recent high without a simultaneous fresh breakdown low.

## Market & Timeframe

- **Instrument:** `bx-market:v2/BINANCE/ETHUSDT` (Spot, cash account, `10,000.00 USDT` starting balance)
- **Candle Series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider`
- **Sample Window:** `2025-01-01T00:00:00Z` to `2026-01-01T04:00:00Z` (**2,192 closed 4-hour bars** stamped at close)
- **Fee & Fill Model:** Binance default maker/taker fee schedule (`10 bps` spot), `barExecution: "ohlcPath"`, `barVolumeShare: 0.10`

## Entry, Sizing & Exit Rules

- **Long Entry (`act.order`):** Market buy (`onlyWhenFlat: true`) when `aroon:up >= 75`, `aroon:down <= 35`, `close > EMA(50)`, `slope(OBV, 5) > 0`, and `risk.cooldown` (`6 bars` / 24h after any losing trade) is clear.
- **Position Sizing (`riskPercent`):** Risks `2.0%` of free quote balance against the `2.0 * ATR(14)` stop distance (`close - 2.0 * ATR(14)` via `ind.math`), capped at `60%` (`maxPercentOfBalance: 60`) of free USDT.
- **Protective Exit & Trail (`risk.exit`):**
  - Initial stop-loss: `2.0 * ATR(14)` below fill price (`anchor: "entry"`).
  - Take-profit target: `2.5R` above entry.
  - Trailing stop: activates at `+1.2R` unrealized profit, trailing `2.0 * ATR(14)` behind bar close.
- **Early Regime-Flip Exit (`act.close`):** Flattens any open long position on bar close if `aroon:down` crosses above `aroon:up`.

## How to Reproduce

All commands run from the repository root (tested on BYTEX commit `a0e400c` with `.NET 10.0.405`).

### 1. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-aroon-obv-regime/strategy.json
```

### 2. Fetch public Binance Spot 4h data into `./catalog-eth-4h`

No exchange API key is required. Build the small loader from `bytex-trading-engine` data docs (pointing `<ProjectReference>` at `src/Bytex.Adapters.Binance` and `src/Bytex.Data`) and run:

```sh
dotnet run --project ../bytex-submissions/venue-load -- ./catalog-eth-4h spot bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider 2025-01-01T00:00:00Z 2026-01-01T00:00:00Z
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog-eth-4h
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xNexel-aroon-obv-regime/strategy.json --catalog ./catalog-eth-4h
```

Dataset SHA-256 checksums (`catalog-eth-4h`):
- `bars/.../segments/02614e3fa78646a5800c67692283ac91.parquet`: `20D1A93167B37C157A3AF68C1DE6A63F09832B887814B472871903E046EEFF55`
- `instruments/bx-market%3Av2%2FBINANCE%2FETHUSDT.json`: `39C3C046E10AF955FFB410F8811BD9EA1C9802088DF6A1C0276D70A041E6AE7C`

### 3. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- --log-level Warning backtest --config examples/community/0xNexel-aroon-obv-regime/backtest.json --output ./reports
```

This writes `reports/0xNexel-aroon-obv-regime/result.json`. Running the command twice produces identical outputs across all trading arrays, equity curves, and statistics (only `runStarted`, `runFinished`, and `elapsedSeconds` differ).

## Backtest Results (`ETHUSDT` 4h Spot, `USDT`)

| Metric | Value | Notes / Units |
| --- | --- | --- |
| Iterations | `2,192` | 4-hour bars (`2025-01-01` -> `2026-01-01`) |
| Orders | `131` | Total submitted/filled orders |
| Closed / Open Positions | `41 / 0` | Sample > 30 closed trades (statistically meaningful) |
| Win Rate | `36.59%` | `15` winners, `26` losers |
| Starting / Ending Balance | `10,000.00 / 9,700.05 USDT` | Cash account (quote `USDT`) |
| Net Realized PnL | `-299.95 USDT (-3.00%)` | Includes `377.14 USDT` total commissions (`10 bps` spot) |
| Profit Factor / Expectancy | `0.93 / -7.32 USDT` | Gross pre-fee PnL was `+77.19 USDT`; spot taker fees drive net negative outcome |
| Max Drawdown | `2,003.46 USDT (20.00%)` | Marked across open equity |
| Sharpe / Sortino Ratio | `-0.08 / -0.13` | Annualized daily returns |
| Bounded Fills (`barVolumeShare`) | `0` (`0.10` cap) | Zero volume-constrained fills |

### Intra-Bar Assumption Sensitivity (`highFirst` vs `lowFirst`)

Re-running with `"barExecution": "highFirst"` and `"barExecution": "lowFirst"` yielded identical results to `ohlcPath` (`41` closed positions, `36.59%` win rate, `9,700.05 USDT` ending balance, `20.00%` max drawdown), confirming zero intra-bar stop-vs-target ambiguity on these 4-hour bars.
