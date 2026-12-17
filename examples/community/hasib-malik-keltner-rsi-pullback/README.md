# Supertrend Keltner-RSI Pullback

An original Bytex v2 JSON strategy document (`hasib-malik-keltner-rsi-pullback`) that trades trend-aligned pullbacks on `BTCUSDT` 1-minute bars using built-in trend, volatility-channel, momentum-latch, risk-gate, and protective-exit nodes.

## Strategy logic

- **Market & timeframe:** `bx-market:v2/SIM/BTCUSDT` (`SIM` cash spot venue) evaluated on `barClose` of 1-minute last-traded bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Trend & regime filter:**
  - `ind.supertrend` (`period = 14`, `multiplier = 3`) must be bullish (`direction > 0`).
  - `ind.adx` (`period = 14`) must confirm trend strength (`adx >= 18`).
- **Stateful pullback arming (`flow.latch`):**
  - While Supertrend is bullish, an `ind.rsi` (`period = 14`) dip below `46` sets `pullbackLatch`.
  - The latch resets automatically whenever Supertrend flips bearish (`direction < 0`) or when the strategy re-enters the `scan` phase after closing a position (`resetOnPhaseEntry: true`).
- **Entry trigger (`cond.cross`):**
  - Enters long (`act.order`, market buy, `onlyWhenFlat: true`) when bar `close` crosses back above the `ind.keltner` midline (`period = 20`, `k = 1.5`, `atrPeriod = 14`) while Supertrend is bullish, ADX >= 18, and `pullbackLatch` is armed.
  - `reclaimMid` (`cond.cross`) stays outside `phases` so its crossing state tracks every closed bar continuously across position management.
- **Risk gates:**
  - `risk.cooldown` enforces a `15`-bar pause after any losing trade (`afterAnyClose: false`).
  - `risk.dailyLoss` halts new entries if realized loss on the UTC day reaches `2%` of free quote balance (`unit: percentOfBalance`).
- **Position sizing:**
  - `act.order` uses `riskPercent` sizing (`0.75%` of free `USDT` balance risked to the `supertrend:value` stop level), bounded by `maxPercentOfBalance: 20` (`20%` max free-balance allocation per entry).
- **Exit & risk management (`risk.exit`):**
  - **Initial stop:** `supertrend:value` minus `0.5 × ATR(14)` (`anchor: "level"`, `offset: { unit: "atr", value: 0.5 }`).
  - **Profit target:** `2.5R` (`target: { unit: "r", value: 2.5 }`).
  - **Trailing stop:** Once unrealized profit reaches `1.2R`, trails `1.5 × ATR(14)` behind bar close (`to: "atr"`, `value: 1.5`).
  - **Time stop:** Closes any remaining open position after `120` bars (`timeStopBars: 120`).
  - Transitions from `scan` to `manage` on `buy:filled`, and back to `scan` on `protect:closed`.

## Parameters

| Parameter | Type | Default | Description |
| --- | --- | --- | --- |
| `supertrendPeriod` | `int` | `14` | Supertrend ATR lookback (bars) |
| `supertrendMult` | `decimal` | `3` | Supertrend ATR multiplier |
| `keltnerPeriod` | `int` | `20` | Keltner Channel EMA period (bars) |
| `keltnerMult` | `decimal` | `1.5` | Keltner Channel ATR multiplier |
| `rsiPeriod` | `int` | `14` | RSI period (bars) |
| `rsiPullback` | `decimal` | `46` | RSI threshold to arm the pullback latch |
| `adxPeriod` | `int` | `14` | ADX period (bars) |
| `adxMin` | `decimal` | `18` | Minimum ADX required for entry |
| `riskPct` | `decimal` | `0.75` | Account balance risked per trade (%) |
| `maxAllocPct` | `decimal` | `20` | Maximum free-balance allocation per entry (%) |
| `stopAtrBuffer` | `decimal` | `0.5` | ATR buffer below Supertrend for initial stop |
| `targetR` | `decimal` | `2.5` | Profit target in multiples of initial risk (R) |
| `trailAfterR` | `decimal` | `1.2` | R-multiple threshold to enable trailing stop |
| `trailAtrMult` | `decimal` | `1.5` | Trailing stop distance behind close (ATR) |
| `timeStopBars` | `int` | `120` | Bar-count time stop (`0` disables) |
| `cooldownBars` | `int` | `15` | Bars to wait after a losing trade |
| `dailyLossPct` | `decimal` | `2` | Daily realized loss limit (% of free balance) |

## Reproduce the run

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Dataset:** Synthetic 1-minute bars generated deterministically by `examples/Bytex.Examples` (`TestData.RandomWalkBars`, `5000` bars, `seed = 7`, `startPrice = 50000`, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, `0.1%` maker/taker fee). No paid API keys or external downloads required.
- **Venue & balances:** `SIM` cash account starting with `1,000,000 USDT` and `10 BTC` (configured in `backtest.json`).

Run these exact commands from the repository root:

```sh
# 1. Generate the deterministic 5,000-bar synthetic catalog (remove any prior ./catalog first)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document (same check run by CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hasib-malik-keltner-rsi-pullback/strategy.json

# 3. Validate against the generated catalog instruments and bar range
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hasib-malik-keltner-rsi-pullback/strategy.json --catalog ./catalog

# 4. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/hasib-malik-keltner-rsi-pullback/backtest.json --output ./reports
```

The Engine writes `reports/hasib-malik-keltner-rsi-pullback/result.json`, which matches the `result.json` committed in this directory.

## Backtest results

Values below are taken directly from `result.json` (run ID `hasib-malik-keltner-rsi-pullback`, `5,000` bars, `0` faulted strategies):

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Total orders | `145` | Orders submitted across the run |
| Total fills | `275` | Order fill events recorded |
| Total positions | `20` | `19` closed, `1` open at end of window (`20` long, `0` short) |
| Closed winners / losers | `10` / `9` | `52.63%` win rate (`0` breakeven) |
| Average trade duration | `7,114.74` s | ~`01:58:35` per closed position |
| Starting balance (`USDT`) | `1,000,000.00` `USDT` | Quote currency (`10.00` `BTC` base starting balance) |
| Ending balance (`USDT`) | `842,147.14` `USDT` | `842,147.1448777` `USDT` (reflects `1` open long holding `+2.723229` `BTC`, ending `12.723229` `BTC`) |
| Realized PnL (`USDT`) | `-1,004.92` `USDT` | `-1,004.91790541` `USDT` |
| Unrealized PnL (`USDT`) | `-196.61` `USDT` | `-196.6126657` `USDT` on the open position |
| Total PnL (`USDT`) | `-1,201.53` `USDT` | `-1,201.53057111` `USDT` (`-0.12%` return) |
| Total commissions (`USDT`) | `7,842.95` `USDT` | `7,842.94506914` `USDT` (`0.1%` taker/maker simulation) |
| Max drawdown (`USDT`) | `4,132.09` `USDT` | `4,132.08898773` `USDT` (`0.41%` peak-to-trough) |
| Sharpe / Sortino ratio | `-1.70` / `-2.48` | `-1.6959` Sharpe, `-2.4793` Sortino |
| Profit factor / Expectancy | `0.92` / `-33.97` `USDT` | `0.9191` profit factor, `-33.9717` `USDT` per closed trade |

## AI-assistance disclosure

This strategy was designed, wired into Bytex v2 document JSON, validated with `Bytex.Cli`, backtested, and documented with AI assistance (Antigravity / Gemini). All node selections, document validations, backtest executions, determinism checks, and reported metrics were verified directly by running the Bytex engine in this repository.
