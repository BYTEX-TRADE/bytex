# LinReg Trend + Keltner Pullback Reclaim

An original version 2 JSON strategy document for BYTEX (`bytex.document`) that trades long pullbacks in confirmed linear trends on spot `BTCUSDT`, combining regression fit quality, directional strength, volume-weighted money flow, and multi-layer risk controls.

## Trading idea

Trend-following entries on 1-minute bars are frequently whipsawed during sideways noise and eroded by spot taker fees (`0.10%` each way). This strategy waits for four independent filters to align before acting on a pullback reclaim:

1. **Trend linearity (`ind.linreg`, period `60`):** Linear regression slope must be strictly positive (`> 0`) and goodness-of-fit `R² >= 0.25`, rejecting choppy drift where a moving average alone looks positive.
2. **Directional confirmation (`ind.adx`, period `14`):** `ADX >= 18` with `+DI > -DI` confirms directional buyer dominance.
3. **Volume-weighted participation (`ind.mfi`, period `14`):** Money Flow Index must sit inside `[45, 78]` — buying pressure is present without entering into an exhausted spike.
4. **Pullback reclaim trigger (`ind.keltner`, EMA `40`, `2.5 × ATR(14)`):** Bar-close cross of `bars:close` back above `keltner:middle` (`confirm: barClose`), capturing continuation after an intraday dip rather than chasing an extension.

## Market & timeframe

- **Market:** `bx-market:v2/SIM/BTCUSDT` (spot cash venue `SIM`, `0.10%` maker / `0.10%` taker fee, `0.01 USDT` price increment, `0.000001 BTC` size increment)
- **Series:** `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute last-traded bars)
- **Dataset:** 7 days (`10,080` 1-minute bars, `2025-01-01T00:01:00Z` to `2025-01-08T00:00:00Z`) generated deterministically by `Bytex.Examples` (`TestData.RandomWalkBars`, `seed = 7`, `startPrice = 50000`).

## Entry, exit & risk rules

- **Phase machine:** Two explicit phases (`entry` → `manage` on `buy:filled`; `manage` → `entry` on `protect:closed`) with `repeat.enabled = true` and `modes.live.allowAiAnnotationConditions = false`.
- **Pre-trade risk gates:**
  - `risk.cooldown`: blocks new entries for `20` bars after any position close (`afterAnyClose: true`) to avoid re-entering into post-stop turbulence.
  - `risk.dailyLoss`: halts new entries if intraday loss reaches `2.0%` of account balance (`unit: percentOfBalance`).
- **Position sizing (`act.order`):** `riskPercent` mode risking `0.75%` of free balance against the stop level (`keltner:lower`), with an explicit notional cap `maxPercentOfBalance: 25` (`onlyWhenFlat: true`).
- **Exit & trade management (`risk.exit`):**
  - **Initial stop:** anchored at `keltner:lower` minus `1.0 × ATR(14)`.
  - **Profit target:** `3.0R`.
  - **Trailing stop:** moves stop to breakeven (`+0%`) once trade reaches `+1.5R`.
  - **Time stop:** closes stagnant positions after `360` bars (6 hours).

## Reproducing the run

Tested on BYTEX commit `0cc833d` with .NET SDK `10.0.405` from the repository root:

```sh
# 1. Generate the deterministic 7-day synthetic BTC/USDT 1m catalog (seed=7, startPrice=50000, 10080 bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10080

# 2. Validate the V2 strategy document against the schema and local catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/primedentalcrm-rgb-linreg-keltner-reclaim/strategy.json \
  --catalog ./catalog

# 3. Run the backtest (writes ./reports/primedentalcrm-rgb-linreg-keltner-reclaim/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/primedentalcrm-rgb-linreg-keltner-reclaim/backtest.json \
  --output ./reports
```

Expected validation output:
```text
LinReg Trend + Keltner Pullback Reclaim: valid (0 warnings)
```

## Key metrics (`result.json`)

Rerunning the backtest produces bit-for-bit identical fills, orders, positions, and currency statistics.

| Metric | Value | Unit / Currency |
| --- | --- | --- |
| Bars processed | `10,080` | 1-minute bars |
| Total orders | `29` | orders |
| Total fills | `25` | fills |
| Total positions | `9` (`8` closed, `1` open) | long positions |
| Win rate (closed) | `50.0%` (`4` winners / `4` losers) | % |
| Starting balance | `100,000.00` | USDT |
| Ending cash balance | `75,446.37645259` | USDT (+ `0.364207` BTC open) |
| Realized PnL | `+615.86633614` | USDT |
| Unrealized PnL | `+230.50296823` | USDT |
| Total PnL | `+846.36930437` (`+0.85%`) | USDT |
| Total commissions | `427.50847951` | USDT (`0.10%` fee) |
| Maximum drawdown | `443.63451041` (`0.44%`) | USDT |
| Profit factor | `1.81` | ratio |
| Expectancy (closed) | `+80.13` | USDT / trade |
| Sharpe / Sortino | `6.60` / `20.68` | ratio |
