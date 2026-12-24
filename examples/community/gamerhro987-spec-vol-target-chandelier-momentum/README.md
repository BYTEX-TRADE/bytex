# Volatility-Targeted Chandelier Momentum (C# Plugin Strategy)

An original compiled C# community strategy (`Strategy<VolTargetChandelierConfig>`) combining dual-EMA + ADX trend filtering with constant-risk ATR volatility-targeted position sizing, a Chandelier high-water trailing stop, a time stop, and a post-loss cooldown.

## Trading Idea

- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Trend & Regime Filter:**
  - `EMA(20) > EMA(60)` and `close > EMA(20)` confirm active bullish trend alignment.
  - `ADX(14) >= 20` filters out low-directionality sideways regimes.
- **Constant-Risk Volatility-Targeted Position Sizing:**
  - Rather than using a fixed coin quantity, every entry computes `stopDistance = 2.0 × ATR(14)` and sizes the order to risk `0.5%` of reference capital (`100,000 USDT`) to the initial stop: `qty = min((referenceCapital × 0.005) / stopDistance, (referenceCapital × 0.20) / close)`, rounded to the instrument's quantity precision via `Instrument.MakeQuantity`.
- **Exit & Risk Rules:**
  - **Initial hard stop:** `entryPrice - 2.0 × ATR(14)`.
  - **Chandelier high-water trailing stop:** tracks the highest bar high since entry and ratchets the active stop up to `max(initialStop, highestHigh - 2.5 × ATR(14))`.
  - **Trend breakdown exit:** exits if `EMA(20) < EMA(60)`.
  - **Time stop:** exits after `360` bars (6 hours) in a position.
  - **Post-loss cooldown:** waits `30` bars after any losing exit before allowing a new entry.

## Reproduce

Tested on Engine commit `0cc833d`, Windows 10 x64, `.NET SDK 10.0.405`.

1. Generate the deterministic synthetic sample catalog (20,000 1-minute bars, built-in seed 7):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

2. Build the C# strategy plugin assembly:

```sh
dotnet build examples/community/gamerhro987-spec-vol-target-chandelier-momentum/VolTargetChandelier.csproj -c Release -o ./plugins/vol-target-chandelier
```

Expected output: `0 Warning(s), 0 Error(s)`.

3. Run the backtest with `--plugins`:

```sh
dotnet run --project src/Bytex.Cli -- --plugins ./plugins/vol-target-chandelier backtest --config examples/community/gamerhro987-spec-vol-target-chandelier-momentum/backtest.json --output ./reports
```

## Key Figures to Verify (`result.json`)

All monetary figures are in **USDT** (starting balance: `100,000.00 USDT`, `0 BTC`):

| Metric | Value |
|---|---|
| Period | `2025-01-01T00:01:00Z` → `2025-01-14T21:20:00Z` (20,000 bars) |
| Orders | `404` |
| Positions | `201` (`201` closed, `0` open at end) |
| Win rate | `28.4%` (`57` winners / `144` losers; avg winner `+98.61 USDT` vs avg loser `-73.49 USDT`, largest winner `+452.57 USDT`) |
| Ending USDT balance | `95,037.62643943 USDT` (`0.000000 BTC`) |
| Net PnL (after fees) | `-4,962.37356057 USDT` (`-4.96%`; gross PnL before fees: `+3,083.03 USDT`) |
| Total fees | `8,045.40781778 USDT` |
| Max drawdown | `5,272.42989903 USDT` (`5.27%`) |

*(Note: on 1-minute synthetic bars with default taker fees, the Chandelier trend-following logic generates `+3,083.03 USDT` in gross PnL with positive payoff skew while commissions dominate net PnL.)*
