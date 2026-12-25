# Keltner-ADX Trend Regime Pullback (`vasco1709274-keltner-adx-pullback`)

An original, risk-managed JSON v2 strategy document for Bytex that combines a directional trend-regime filter (ADX + DI), a Keltner midline pullback-reclaim trigger, a volume-weighted exhaustion guard (MFI), and layered portfolio/position risk controls.

## Trading Idea

Trend-following breakouts frequently suffer whipsaws in range-bound markets, while naive mean-reversion entries buy into falling knives. This strategy separates **regime selection**, **pullback entry timing**, **exhaustion filtering**, and **risk management** into distinct graph stages:

1. **Regime Filter (`ind.adx`, period 14):** Only arms entries when `ADX >= 20` (trending market) **and** `+DI > -DI` (bullish directional dominance).
2. **Pullback-Reclaim Entry (`ind.keltner`, period 20, k = 1.5, ATR 14 + `cond.cross`):** Waits for price to dip below the Keltner middle line and confirm a bar-close cross back **above** `keltner:middle`.
3. **Volume Exhaustion Guard (`ind.mfi`, period 14):** Requires `MFI < 70` so entries do not chase climax volume spikes.
4. **Circuit Breakers (`risk.cooldown` + `risk.dailyLoss`):**
   - **Cooldown:** Blocks re-entry for `15` bars after any position close (`afterAnyClose: true`) to prevent stop-out churn.
   - **Daily Loss Limit:** Halts new entries for the rest of the UTC day if realized + unrealized daily loss reaches `3%` of balance (`percentOfBalance`).
5. **Position Sizing & Exit Management (`act.order` + `risk.exit`):**
   - **Volatility-scaled sizing:** Risks `1%` of account equity per trade (`riskPercent`), anchored to the Keltner lower band and `ATR(14)`.
   - **Initial stop:** Placed at `keltner:lower - 0.5 * ATR(14)`.
   - **Asymmetric target:** `2.5R` profit target.
   - **Breakeven trail:** Moves the stop to breakeven once the trade reaches `+1.0R`.
   - **Time stop:** Closes stagnant positions after `120` bars.
   - **Phase state machine:** Transitions cleanly between `entry` (armed) and `manage` (in position) via `buy:filled` and `protect:closed`.

## Market, Timeframe & Parameters

- **Market:** `bx-market:v2/SIM/BTCUSDT` (1-minute spot bars, `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Starting Balance:** `100,000 USDT` (cash account on `SIM`)
- **Exposed Sweepable Parameters:** `adxPeriod` (14), `adxMin` (20), `keltnerPeriod` (20), `keltnerMult` (1.5), `mfiCap` (70), `stopAtrBuffer` (0.5), `targetR` (2.5), `riskPct` (1%), `cooldownBars` (15), `timeStopBars` (120).

## Reproduce the Run

Tested on engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (`.NET 10.0.405`, Linux x64) using the repository's deterministic synthetic catalog generator (10,000 1-minute BTC/USDT bars, zero external subscriptions or API keys required).

From the repository root:

```sh
# 1. Generate the deterministic 10,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 2. Validate the strategy document (standalone and against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vasco1709274-keltner-adx-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vasco1709274-keltner-adx-pullback/strategy.json --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/vasco1709274-keltner-adx-pullback/backtest.json --output ./reports
```

The Engine writes `./reports/vasco1709274-keltner-adx-pullback/result.json`. Rerunning the command reproduces the exact same orders, fills, positions, and USDT/BTC figures.

## Reported Figures to Check

From `result.json` / `summary.txt` (currency: `USDT`, base asset: `BTC`):

```text
Backtest vasco1709274-keltner-adx-pullback (BACKTESTER-001)
  Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-07T22:40:00.0000000Z
  Iterations:  10000 in 1.541s
  Orders:      192   Positions: 61 (closed 60, open 1)
  Win rate:    31.7 %   Winners: 19   Losers: 41   Avg duration: 00:54:30
  [USDT] start 100,000.00  end 366.96048802  pnl -3,927.90532413 (-3.93%)  realized -4,375.07570896  unrealized 447.17038483  fees 11,627.55431476
           max drawdown 5,384.9463343 (5.37%)  sharpe -5.57  sortino -6.19  profit factor 0.72  expectancy -71.33
  [BTC] start 0.00  end 1.383569  pnl 0.00 (0.00%)  realized 0.00  unrealized 0.00  fees 0.00
           max drawdown 0.00 (0.00%)  sharpe 0.00  sortino 0.00  profit factor 0.00  expectancy 0.00
```

- **Iterations:** 10,000 bars (2025-01-01T00:01:00Z to 2025-01-07T22:40:00Z)
- **Closed positions:** 60 (19 winners, 41 losers; 31.7% win rate; avg duration 00:54:30)
- **Max drawdown (USDT):** 5,384.95 USDT (5.37%)
- **Total PnL (USDT):** -3,927.91 USDT (-3.93%), after 11,627.55 USDT in taker fees on the synthetic 1-minute random-walk catalog (gross PnL before fees is positive at +7,699.65 USDT).
