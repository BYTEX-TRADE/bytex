# ADX-Gated Keltner Pullback Reclaim (`houzhongyu-adx-keltner-pullback`)

An original **BYTEX Strategy Document v2.0** (`strategy.json`) that enters long only when an active uptrend (`ADX > 26`, `+DI > -DI`) experiences an orderly pullback below the Keltner Channel midline (`30`-bar EMA, `2.0 × ATR(14)`), holds above the lower Keltner band, and reclaims the midline on a closed bar while RSI remains below `65`.

Every entry is governed by multi-layer risk controls: post-loss cooldown (`risk.cooldown`), UTC daily realised loss limit (`risk.dailyLoss`), risk-percent position sizing bounded by an explicit `20%` balance cap (`act.order` with `riskPercent` + `maxPercentOfBalance`), and a `risk.exit` bracket with an ATR-buffered lower-Keltner stop, `2.5R` profit target, `+0.1%` breakeven lock-in trail after `1.2R`, and a `180`-bar time stop.

## Strategy design

| Component | Implementation |
| --- | --- |
| **Market & timeframe** | `bx-market:v2/SIM/BTCUSDT`, 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`) |
| **Trend regime filter** | `ind.adx(14) > 26` and `adx:plusDi > adx:minusDi`, plus `ind.rsi(14) < 65` |
| **Pullback latch (`flow.latch`)** | Armed when `bars:low < kc:middle`; reset if `bars:close < kc:lower` (trend breakdown) or on entering the `seek` phase |
| **Entry trigger** | `cond.cross` (`bars:close` crossing above `kc:middle`, `confirm: "barClose"`) while `regimeOk`, `pullbackArmed`, and `riskOk` are all true |
| **Risk gates** | `risk.cooldown` (`15` bars after a losing close) and `risk.dailyLoss` (`2.0%` of free quote balance) |
| **Position sizing** | `act.order` (`side: "buy"`, `orderType: "market"`, `onlyWhenFlat: true`), `mode: "riskPercent"`, `value: 0.75%` of balance risked to `kc:lower`, capped by `maxPercentOfBalance: 20%` |
| **Exit management (`risk.exit`)** | Stop anchored at `kc:lower` minus `1.0 × ATR(14)`; target at `2.5R`; trail to breakeven (`+0.1%`) after `1.2R`; `timeStopBars: 180` |
| **Phase machine** | `seek` (initial) → `manage` on `buy:filled` → `seek` on `protect:closed` (`repeat.enabled: true`) |

## Dataset and Engine version

- **Engine commit:** `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Engine `1.0.1`, `.NET 10.0.405`)
- **Dataset generator:** Built-in deterministic synthetic sample catalog from `examples/Bytex.Examples` (`TestData.RandomWalkBars`, `startPrice = 50000`, `seed = 7`, `5,000` 1-minute `SIM/BTCUSDT` bars covering `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`).
- **Venue & execution assumptions (`backtest.json`):** `SIM` venue, `cash` account, `netting` OMS, `ohlcPath` bar execution, starting balance `100,000 USDT` (`0 BTC`), default `SIM` instrument fee schedule (`0.10%` maker / `0.10%` taker; no custom overrides).
- *Note:* Results on synthetic random-walk bars verify deterministic graph execution, risk gating, and fee accounting; they are not claims of live trading edge.

## Reproduce the run

From the repository root:

```sh
# 1. Generate the deterministic 5,000-bar sample catalog (seed = 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document against both schema rules and the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/houzhongyu-adx-keltner-pullback/strategy.json \
  --catalog ./catalog

# 3. Run the backtest (writes ./reports/houzhongyu-adx-keltner-pullback/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/houzhongyu-adx-keltner-pullback/backtest.json \
  --output ./reports
```

## Verified figures (`result.json`)

Checked across two independent runs on macOS arm64 (`.NET 10.0.405`); both runs produced identical orders, fills, equity curves, and summary metrics (only wall-clock timestamps differed):

| Metric | Value | Unit / Currency |
| --- | ---: | --- |
| Document validation | `valid (0 warnings)` | `Bytex.Cli documents validate` |
| Bars processed (`iterations`) | `5,000` | 1-minute bars (`2025-01-01T00:01Z` → `2025-01-04T11:20Z`) |
| Orders (`totalOrders`) | `40` | orders (entry + protective stop/target/time-stop) |
| Fills (`fills.csv`) | `27` | executions (`4` maker target fills, `23` taker entry/stop/time-stop fills) |
| Positions (`totalPositions`) | `12` | `12` closed, `0` open (`7` winners / `5` losers, `58.3%` win rate) |
| Starting balance | `100,000.00` | `USDT` (`0.00 BTC`) |
| Final account value (`endingBalance`) | `100,827.50998189` | `USDT` (`0.00 BTC`) |
| Realized / total PnL | `+827.50998189` (`+0.83%`) | `USDT` (net of fees) |
| Total commissions (`totalCommissions`) | `483.40141742` | `USDT` |
| Maximum drawdown (`maxDrawdown`) | `311.42484484` (`0.31%`) | `USDT` |
| Profit factor | `3.85` | ratio (`avg winner +159.69 USDT`, `avg loser -58.07 USDT`) |
| Expectancy | `+68.96` | `USDT` per closed position |
| Average holding duration | `02:06:05` (`7,565 s`) | wall-time per closed position |
| Faulted strategies | `0` | count |
