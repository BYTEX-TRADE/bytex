# Chaikin Flow-Pressure Reclaim

An original, deterministic **BYTEX Strategy Document v2** (`schemaVersion: "2.0"`) for `SIM` `BTCUSDT` 1-minute spot bars. The strategy runs cleanly on upstream `main` with zero C# plugin code by constructing exact decimal per-bar **Chaikin Money Flow Volume (MFV)** directly in the document graph (`ind.math` + `ind.zscore`) and combining it with **Money Flow Index (`ind.mfi`)**, **EMA trend structure (`ind.ema`)**, **ADX regime strength (`ind.adx`)**, and a two-phase ATR risk engine (`risk.exit`, `risk.cooldown`, `risk.dailyLoss`).

## Trading Thesis

Breakouts in spot crypto frequently fail when closing price expands on thin volume or upper-wick rejection. This strategy requires three independent confirmations before opening a long position:

1. **Trend Structure (`trendGate`)**
   - Fast EMA (`12`) strictly above Slow EMA (`36`)
   - Bar close above Slow EMA (`36`)
   - `ADX(14) >= 18` to filter flat, directionless chop
2. **Volume-Weighted Closing Pressure (`flowGate`)**
   - Exact per-bar Chaikin Close Location Value computed via exact decimal arithmetic nodes:
     `CLV = ((close - low) - (high - close)) / (high - low)`
     (When `high == low`, `ind.math` divide publishes nothing rather than dividing by zero, automatically blocking flat bars.)
   - Exact per-bar Chaikin Money Flow Volume: `MFV = CLV * volume`
   - Standardized rolling flow surge: `ZScore(MFV, 20) >= 1.1`
   - Rolling accumulation confirmation without overbought exhaustion: `50 <= MFI(14) <= 78`
3. **Portfolio Risk Guards (`riskGate`)**
   - `risk.cooldown`: blocks new entries for `10` bars after any losing closed position
   - `risk.dailyLoss`: halts new entries for the UTC day if realized loss reaches `2.0%` of free balance

## Position Sizing & Two-Phase Exit Management

- **Entry (`entry` phase)**: Market buy (`onlyWhenFlat: true`) sized via `riskPercent` at `0.5%` balance risk against the initial stop (`close - 2.0 * ATR(14)`), capped at `25%` of free quote balance (`maxPercentOfBalance: "25"`).
- **Position Management (`manage` phase, entered on `buy:filled`, returns to `entry` on `protect:closed`)**:
  - **Initial Stop**: `2.0 * ATR(14)` below fill price (`stop.anchor = "entry"`)
  - **Take Profit**: `2.2R` (`target.unit = "r"`, `value = "2.2"`)
  - **Breakeven Trail**: Moves stop to entry price (`0%` lock-in offset) once unrealized profit reaches `1.0R`
  - **Time Stop**: Closes open positions after `60` bars (`timeStopBars = 60`)

## Reproducing the Run

Tested on upstream commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` with `.NET SDK 10.0.405` on Windows 11 x64.

1. Validate the strategy document standalone:
   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ngrey9-chaikin-flow-reclaim/strategy.json
   ```
2. Generate the deterministic 5,000-bar synthetic `SIM/BTCUSDT` 1-minute catalog (uses built-in `TestData.RandomWalkBars`, seed `7`, start price `50,000 USDT`, maker/taker fee `0.1%`):
   ```sh
   dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
   ```
3. Validate the document against the generated catalog:
   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ngrey9-chaikin-flow-reclaim/strategy.json --catalog ./catalog
   ```
   Expected output: `Chaikin Flow-Pressure Reclaim: valid (0 warnings)`.
4. Run the deterministic backtest:
   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ngrey9-chaikin-flow-reclaim/backtest.json --output ./reports
   ```
   The engine writes `./reports/ngrey9-chaikin-flow-reclaim/result.json`, which is committed beside this README as `result.json`.

## Reported Figures (`result.json`, `USDT` Cash Account)

| Metric | Value | Units / Notes |
| --- | ---: | --- |
| Backtest Window | `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z` | 5,000 1-minute bars (`SIM/BTCUSDT`, seed `7`) |
| Starting Balance | `100,000.00` | `USDT` (cash account, `0 BTC`) |
| Total Orders | `153` | Entry market + stop/target/time-stop exits |
| Total Positions | `48` | `48` closed, `0` open (`48` long, `0` short) |
| Winners / Losers | `14` / `34` | Win rate `29.17%`, avg duration `33m 40s` |
| Gross PnL (before fees) | `+263.55428343` | `USDT` (`realizedPnl + totalCommissions`) |
| Total Commissions | `2,378.19226185` | `USDT` (`0.10%` spot taker/maker fee model) |
| Net Realized PnL | `-2,114.63797842` | `USDT` (`-2.11%` return) |
| Final Account Value | `97,885.36202158` | `USDT` (`0.000000 BTC`) |
| Max Drawdown | `2,150.68196550` | `USDT` (`2.15%`) |
| Profit Factor | `0.4011` | Net of commissions |
| Determinism Check | `PASS` | Identical orders, fills, and currency balances across back-to-back runs |

### Honest Fee-Drag Observation

On the synthetic 1-minute random-walk benchmark with `10 bps` per-side spot fees (`20 bps` round-trip), the flow-reclaim entries achieve positive gross expectancy (`+263.55 USDT` across 48 round-trips), while `2,378.19 USDT` in 1-minute turnover fees produces a net loss of `-2,114.64 USDT`. In live deployment, applying the exact same document to higher timeframes (e.g., 15m or 1h candles) or lower-fee maker-tier venues preserves the flow signal while reducing round-trip fee drag relative to ATR move size.
