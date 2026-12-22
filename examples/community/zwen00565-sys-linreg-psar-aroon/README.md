# LinReg R² + Aroon + Parabolic SAR Trend Filter

An original, long-only, V2 JSON strategy document (`schemaVersion: "2.0"`) for `BYTEX-TRADE/bytex`. It filters out noisy sideways markets by requiring **linear trend fit quality** (`R²`) alongside **directional leadership** (Aroon) and **trend alignment** (Parabolic SAR), and wraps every position in multi-layer account and trade-level risk controls.

## Trading Idea

Many breakout or crossover rules suffer repeated whipsaws during choppy regimes. This strategy only opens a long position when all three independent views agree on a single completed 1-minute bar:

1. **Statistical trend quality (`ind.linreg`, period `48`)**: The least-squares regression slope must be positive (`slope > 0`) **and** the goodness-of-fit must clear a quality floor (`rSquared >= 0.65`), avoiding erratic spikes.
2. **Directional leadership (`ind.aroon`, period `40`)**: Recent highs must dominate recent lows (`up >= 80` and `down <= 20`).
3. **Trend confirmation (`ind.psar`, step `0.02`, max `0.2`)**: Parabolic SAR must be in bullish alignment (`direction > 0`).

### Exit & Risk Rules

- **Initial protective stop (`risk.exit`)**: Anchored at the current Parabolic SAR value (`psar:value`) with an ATR buffer (`1.5 × ATR(14)`) below it.
- **Profit target & trailing (`risk.exit`)**: `3.0R` target; after reaching `1.0R` unrealized profit, the stop trails to breakeven plus a `0.1%` lock-in.
- **Time stop (`risk.exit`)**: Closes any position still open after `480` bars (`8` hours on 1m bars).
- **Confirmed SAR-flip exit (`cond.holdFor` + `act.close`)**: Inside the `manage` phase, closes early only after Parabolic SAR stays bearish (`direction < 0`) for `3` consecutive bars (`exitConfirmBars = 3`), preventing premature exits from single-bar noise.
- **Account & trade guardrails**:
  - `risk.maxPositions`: at most `1` open position on the instrument.
  - `risk.dailyLoss`: halts new entries for the UTC day once realized loss reaches `2.0%` of free quote balance.
  - `risk.cooldown`: waits `60` bars after any losing trade before re-entering.
  - **Position sizing (`act.order`)**: `riskPercent = 0.75%` per trade based on entry-to-SAR stop distance, capped by `maxPercentOfBalance = 25%` of free USDT balance.

## Market & Dataset

- **Instrument**: `bx-market:v2/SIM/BTCUSDT` (spot, `Cash` account, `0.1%` maker / `0.1%` taker fee)
- **Candle series**: `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` (1-minute bars)
- **Starting balance**: `100,000 USDT`
- **Data source**: Deterministic synthetic random-walk catalog generated directly by `Bytex.Examples` (`TestData.RandomWalkBars`, `startPrice = 50,000`, `seed = 7`, `10,000` bars from `2025-01-01T00:01:00Z` to `2025-01-07T22:40:00Z`) — no network access or subscription required.
- **Engine commit**: `9a6856b11a0cf7aad80eb03e0866953200437563` (`.NET 10.0.405`, macOS ARM64)

## Reproduce

Run all commands from the repository root:

```sh
# 1. Generate the deterministic 10,000-bar synthetic catalog (seed 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 2. Validate the V2 strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/zwen00565-sys-linreg-psar-aroon/strategy.json \
  --catalog ./catalog

# 3. Run the backtest (writes ./reports/zwen00565-sys-linreg-psar-aroon/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/zwen00565-sys-linreg-psar-aroon/backtest.json \
  --output ./reports
```

Validation output:

```text
LinReg R2 + Aroon + Parabolic SAR Trend Filter: valid (0 warnings)
```

## Verifiable Results (`result.json`)

| Metric | Value | Unit |
| --- | ---: | --- |
| Iterations | `10,000` | 1-minute bars |
| Total orders | `304` | orders |
| Total positions | `76` (closed: `76`, open: `0`, long: `76`, short: `0`) | positions |
| Win rate | `11.84%` (`9` winners / `67` losers) | % |
| Starting balance | `100,000.00` | USDT |
| Ending balance | `95,442.65367774` | USDT |
| Realized / total PnL | `-4,557.34632226` (`-4.56%`) | USDT |
| Total commissions | `3,707.73049370` | USDT |
| Max drawdown | `4,557.34632226` (`4.56%`) | USDT |
| Average hold duration | `670.2631578` (`00:11:10.2631578`) | seconds |
| Faulted strategies | `[]` | — |

### Determinism Check

Running the backtest twice produced byte-identical `result.json` output on every trading, order, position, fee, equity curve, and drawdown field; only the wall-clock metadata fields (`runStarted`, `runFinished`, `elapsedSeconds`) differed between runs.

### Iteration Note (Fee Churn Reduction)

An earlier draft (`regPeriod = 24`, `minR2 = 0.40`, immediate 1-bar PSAR flip exit, `cooldownBars = 15`) produced `192` positions, `9,084.08 USDT` in fees, and `11.08%` max drawdown on the same 10,000 synthetic 1-minute bars (`0.2%` round-trip taker fees). Tightening the linearity gate (`minR2 = 0.65`, `regPeriod = 48`), adding a 3-bar flip confirmation (`cond.holdFor`), and raising cooldown to `60` bars reduced closed trades by `60%` (`192 → 76`), commissions by `59%`, and max drawdown by `59%` (`11.08% → 4.56%`). Because the built-in generator is a synthetic random walk without real trend persistence, the strategy is expected to show negative net return after taker fees on this benchmark dataset; the example demonstrates multi-factor regime filtering, V2 phase transitions, and reproducible risk controls.

## Files

- `strategy.json` — V2 strategy document (validates with `0` warnings)
- `backtest.json` — runnable CLI backtest configuration
- `result.json` — Engine output produced by the exact commands above
- `README.md` — strategy documentation and reproduction guide
