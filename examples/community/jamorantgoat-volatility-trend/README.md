# Volatility-adaptive trend — Supertrend regime + EMA direction

A long-only trend strategy in which **volatility does three jobs at once**, instead of
being a fixed stop distance bolted onto a signal:

1. **Regime.** The Supertrend band (ATR period 30, width 5× ATR) defines the trend
   state. The strategy only looks for longs while the band sits below price
   (`direction > 0`); a flip of the band is also one of the exit triggers.
2. **Position size.** Orders are sized with `riskPercent`: the quantity is chosen so
   that a stop-out at the Supertrend level costs 0.5% of the balance. When volatility
   widens the band, the same risk budget automatically buys less; when the band is
   tight it buys more, bounded by a 40%-of-balance notional ceiling so a very tight
   band cannot lever the account up.
3. **Entry refusal.** An ATR-percent ceiling (`ATR(14) / close < 0.0035`) refuses
   entries during volatility blow-offs, when the band is so wide that the risk-sized
   position would be noise-sized and slippage dominates.

Direction comes from a slower EMA: the close must be above the EMA(360) **and** the
EMA must still be rising (10-bar percent slope > 0). The whole four-condition regime
(Supertrend bullish, above EMA, EMA rising, volatility sane) must then **persist for
60 consecutive bars** before buying. That confirmation window is the anti-whipsaw
device: on 1-minute bars, an unconfirmed regime flip is mostly noise, and the
iteration log below shows it was the single biggest lever on results.

This is not a parameter change of a shipped example. `ema-cross` trades every EMA
crossing in both directions of the signal with a fixed size; `breakout-retest` buys a
range break with an RSI cap and a 2R target; `support-bounce` buys a held support
level. This entry combines a volatility-band regime, an EMA level-and-slope
direction filter, a volatility ceiling, a persistence confirmation, and
band-distance risk sizing, and it deliberately has **no fixed profit target** — a
trend trade is left to run until the trend breaks.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot, long-only, cash account).
- Input: 1-minute last-price candles, evaluated at each bar close.
- The periods above are tuned for 1-minute bars (EMA 360 ≈ 6 hours, confirmation
  60 bars ≈ 1 hour). Retargeting to another symbol is one edit in `strategy.json`;
  retargeting to another timeframe means re-checking every period.

## Entry conditions (all must hold, then persist)

| # | Condition | Node |
| --- | --- | --- |
| 1 | Supertrend direction > 0 (band below price) | `stBull` |
| 2 | Close > EMA(360) | `aboveEma` |
| 3 | EMA slope over 10 bars > 0 | `slopeUp` |
| 4 | ATR(14) / close < 0.0035 | `volOk` |
| 5 | Conditions 1–4 true for 60 consecutive bars | `confirmed` (`cond.holdFor`) |
| 6 | Not in post-loss cooldown, daily loss limit not hit | `cooldown`, `dailyLoss` |

The entry is a market buy, only when flat. Entry conditions live in the `entry`
phase; the fill moves the document to the `manage` phase, so the confirmation
counter resets cleanly for the next trade.

## Exit conditions (first one wins)

- **Trend break:** Supertrend flips bearish, or the close falls back below the
  EMA(360) — `act.close` flattens at market.
- **Protective stop:** placed at the Supertrend level minus 0.5× ATR
  (`risk.exit`, level-anchored), so the stop distance is exactly the distance the
  position was sized against.
- **Trailing stop:** after +1R, the stop trails 3× ATR behind price. There is no
  fixed target; the trail and the trend-break exit are how winners are harvested.
- **Time stop:** 2,880 bars (48 hours) maximum holding time.

## Position sizing and risk rules

- `riskPercent` sizing: 0.5% of balance at risk to the Supertrend stop level,
  `maxPercentOfBalance` ceiling of 40% notional.
- One position at a time (`onlyWhenFlat`), long-only, no leverage (cash account).
- **Cooldown:** no new entry for 480 bars (8 hours) after a losing close.
- **Daily loss limit:** entries stop for the UTC day after 2% of balance is lost.
- Every parameter above is a named document parameter (`stPeriod`, `stMult`,
  `emaPeriod`, `confirmBars`, `atrPctCap`, `riskPct`, `stopBufferAtr`, `trailAtr`,
  `cooldownBars`, `timeStopBars`) and can be swept with `parameterOverrides`.

## Backtest setup (`backtest.json`)

- Engine commit: `0cc833d` (this repository, `examples/community` at that commit).
- Data: the repository's own synthetic catalog generator — a seeded random walk,
  **seed 7**, start price 50,000 USDT, 20,000 one-minute bars from
  2025-01-01T00:01Z to 2025-01-14T21:20Z. No subscription or external data needed;
  anyone can regenerate byte-identical input with the command below.
- Starting balance: 100,000 USDT, 0 BTC. Instrument fees come from the sample
  instrument definition: 0.1% maker / 0.1% taker. Bar execution is `ohlcPath`, so
  resting stops fill along each bar's own path; market orders take simulated fills
  including partial fills (137 fills for 102 orders).
- `parameterOverrides` is empty: the reported run uses the document defaults.

### Honest caveats — read before quoting the numbers

- The seeded generator has a **positive drift by construction**
  (`(random - 0.48) * price * 0.002` per bar in `TestData.RandomWalkBars`), and this
  series rises from ~50,000 to ~92,500 USDT (+85%). A long-only strategy *should*
  make money on it; buy-and-hold makes far more. The result below demonstrates the
  mechanics — regime filtering, risk sizing, fee control, drawdown containment —
  **not** a market edge. Do not read it as expected live performance.
- Fees are the dominant cost: 3,580.57 USDT of commissions against 2,810.86 USDT of
  net profit. On real 1-minute data with wider spreads this design would need the
  confirmation/cooldown discipline even more, or a slower timeframe.
- Sharpe/Sortino in `result.json` are annualised from 1-minute equity points over
  14 days; they are not comparable to daily-return Sharpe ratios and are not
  headline figures here.

## Reported result (`result.json`)

Currency: USDT. Final account value is the USDT ending balance (the run ends flat,
0 BTC, so balance and equity coincide).

| Figure | Value |
| --- | ---: |
| Fills | 137 (102 orders, partial fills included) |
| Positions | 44 (44 closed, 0 open; 25 winners / 19 losers, win rate 56.8%) |
| Starting balance | 100,000.00 USDT |
| **Final account value** | **102,810.86 USDT** (+2.81%) |
| Realised P&L | +2,810.86 USDT |
| Commissions | 3,580.57 USDT |
| **Maximum drawdown** | **966.42 USDT (0.95%)** |
| Profit factor | 1.74 |
| Average holding time | 2 h 10 min |

## Iteration log (how the defaults were reached)

All runs: same catalog (seed 7, 20,000 bars), same 100,000 USDT start. Only the
listed parameters changed between rounds, via `parameterOverrides`; the final
defaults were then baked into `strategy.json` and re-run with an empty override
object to produce `result.json`.

| Round | Change | Fills | Positions | Final equity (USDT) | Fees (USDT) | Max DD (USDT) |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 1 | First cut: ST 20×3, EMA 120, confirm 10, cooldown 60, trail 2×ATR | 525 | 174 | 92,508.52 | 13,405.35 | 8,053.15 |
| 2 | ST 30×4, EMA 240, confirm 45, cooldown 240 | 213 | 68 | 98,089.53* | 5,390.86 | 3,627.48 |
| 3a | ST 30×5, EMA 360, confirm 90, cooldown 480, trail 3×ATR | 139 | 41 | 101,601.83 | 3,304.50 | 1,282.82 |
| 3b | ST 30×4.5, EMA 240, confirm 60, cooldown 360, trail 2.5×ATR | 173 | 56 | 101,624.30* | 4,503.94 | 1,357.72 |
| 4a | 3a with confirm 60 (**chosen defaults**) | 137 | 44 | **102,810.86** | 3,580.57 | **966.42** |
| 4b | 3a with ST width 6×ATR | 145 | 44 | 102,660.25 | 3,583.48 | 1,170.64 |
| 4c | 3a with cooldown 240 | 188 | 54 | 102,028.43* | 4,348.35 | 1,491.01 |

\* Run ended with a position still open; final equity is the last point of the USDT
equity curve (cash plus marked BTC), not the cash balance alone.

What the rounds showed:

- Round 1 lost money *before* any signal-quality question could be asked: gross
  P&L was positive but 174 trades in 14 days paid 13,405 USDT in fees. On 1-minute
  bars, turnover control **is** the strategy.
- Every step that lengthened the confirmation window, widened the band, or
  lengthened the post-loss cooldown cut fills, fees and drawdown together.
- The neighbourhood of the chosen defaults (rounds 3a/4a/4b/4c) is uniformly
  positive with drawdown near 1%, so the defaults are not a knife-edge optimum of
  this one seed — but it is still one synthetic seed, per the caveats above.

## Reproduce the run

From the repository root:

```sh
# 1. Generate the deterministic synthetic catalog (seed 7, 20,000 bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate the strategy document (add --catalog for instrument/data checks)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/jamorantgoat-volatility-trend/strategy.json \
  --catalog ./catalog
# -> valid (0 warnings)

# 3. Run the backtest; the engine writes reports/jamorantgoat-volatility-trend/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jamorantgoat-volatility-trend/backtest.json \
  --output ./reports
```

Paths in `backtest.json` (`./catalog`, `./reports`, and the document path) are
relative to the repository root, matching the commands above. Re-running step 3
reproduces the same fills and figures (verified: identical `fills.csv` and identical
order/position/P&L/drawdown values across two runs; only run timestamps and elapsed
time differ in `result.json`).

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | Engine version 2 strategy document (the strategy itself) |
| `backtest.json` | Runnable backtest configuration (SIM venue, synthetic catalog, 100,000 USDT) |
| `result.json` | Engine JSON result from the configuration above |
| `README.md` | This file |
