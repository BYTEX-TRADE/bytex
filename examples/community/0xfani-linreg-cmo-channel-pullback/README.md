# Regression Channel Pullback with CMO Momentum Filter

An original BYTEX version 2 strategy document (`strategy.json`) that trades long pullbacks inside a verified linear-regression uptrend on `SIM` `BTCUSDT` 1-minute candles (`bx-market:v2/SIM/BTCUSDT`).

## Trading Idea

Mean-reversion entries often fail when they catch structural downtrends, while trend-following entries often buy overextended highs. This strategy separates regime detection from entry timing using two statistical fits plus a momentum exhaustion filter:

1. **Trend quality gate (`ind.linreg`, 60 bars):** Requires a positive least-squares slope (`slope > 0`) and a minimum coefficient of determination (`rSquared >= 0.20`) so entries are only considered during structured upward drift rather than choppy noise.
2. **Pullback location (`level.channel`, 40 bars, `k = 1.5`):** Requires the bar close to touch or dip below the lower 1.5-sigma linear-regression channel band (`close <= channel.lower`).
3. **Momentum exhaustion (`ind.cmo`, 14 bars):** Requires the Chande Momentum Oscillator to be oversold (`CMO <= -20`), confirming short-term selling pressure into the channel floor.

## Market & Timeframe

- **Venue / Market:** `SIM` / `bx-market:v2/SIM/BTCUSDT` (cash, netting OMS)
- **Candle Series:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars, bar-close evaluation)
- **Dataset:** Engine-generated synthetic sample catalog (`5,000` bars covering `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`), generated directly from `examples/Bytex.Examples`.

## Entry, Position Sizing & Risk Rules

- **Entry (`act.order`):** Market buy when all signal conditions and risk guards pass (`onlyWhenFlat: true`).
- **Position Sizing:** `percentOfBalance` at `10%` of free `USDT` balance per trade, with a hard ceiling of `maxPercentOfBalance: 20%`.
- **Exit & Protection (`risk.exit`):**
  - **Stop-loss:** Anchored at fill price (`entry`), offset `2.0 * ATR(14)` below entry.
  - **Profit target:** `2.0 R` (twice the initial entry-to-stop distance).
  - **Trailing stop:** Activates at `+1.0 R` unrealized profit, trailing `1.5 * ATR(14)` behind the bar close (never loosens).
  - **Time stop:** Closes any position still open after `60` bars (1 hour on 1m candles).
- **Portfolio Guards:**
  - `risk.cooldown`: `15`-bar cooldown after a losing close (`afterAnyClose: false`).
  - `risk.dailyLoss`: Halts new entries if UTC daily loss reaches `2.0%` of balance.
  - `risk.maxPositions`: Caps open positions on this instrument at `1`.

## Reproduce the Run

Tested on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (.NET `10.0.405`). Run all commands from the repository root:

```sh
# 1. Generate the deterministic 5,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the v2 strategy document (standalone and against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/0xfani-linreg-cmo-channel-pullback/strategy.json --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/0xfani-linreg-cmo-channel-pullback/backtest.json --output ./reports
```

The Engine writes `reports/0xfani-linreg-cmo-channel-pullback/result.json`, matching the committed `result.json` bit-for-bit on every deterministic field (all orders, fills, positions, equity curve, and statistics; only wall-clock `runStarted`, `runFinished`, and `elapsedSeconds` vary).

## Reported Figures (`result.json`)

Backtest assumptions: `100,000.00 USDT` starting balance, `0.05%` (`0.0005`) percent fee model, `ohlcPath` bar execution, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`.

| Metric | Value | Units / Notes |
| --- | ---: | --- |
| Bars processed (`iterations`) | `5,000` | 1m bars (`2025-01-01` to `2025-01-04`) |
| Total orders (`totalOrders`) | `137` | Entry, stop, target, and time-stop orders |
| Total fills (`fills.length`) | `92` | Individual fill events |
| Positions (`totalPositions`) | `43` | `43` closed, `0` open (`21` winners / `22` losers) |
| Win rate (`trades.winRate`) | `48.84%` | `0.4883720930232558` |
| Starting balance | `100,000.00` | `USDT` |
| Final account value (`endingBalance`) | `100,014.64` | `USDT` (`100014.64329213`) |
| Net realized PnL (`totalPnl`) | `+14.64` | `USDT` (`+0.0146%`) |
| Total commissions (`totalCommissions`) | `429.88` | `USDT` (`429.87969298`) |
| Maximum drawdown (`maxDrawdown`) | `238.40` | `USDT` (`0.2384%`) |
| Profit factor | `1.02` | `1.0191700947389177` |
| Sharpe / Sortino ratio | `0.37` / `0.53` | Annualized from equity curve |
| Expectancy | `+0.34` | `USDT` per closed position |

## Caveats & Next Steps

- This run uses 3.5 days of synthetic 1-minute data (`write-sample-catalog`) so any reviewer can reproduce the exact numbers offline with zero external dependencies.
- Commissions (`429.88 USDT`) are nearly 30× the net PnL (`14.64 USDT`) on 1-minute bars. Moving to higher timeframes (e.g., 1h or 4h spot data imported via `bytex catalog import-csv`) and testing out-of-sample across trending vs. ranging regimes is required before live or paper deployment.
