# SOL Keltner Reclaim

A long-only trend pullback strategy for OKX SOL-USDT spot (`bx-market:v2/OKX/SOL-USDT`) on 4-hour candles, written as a V2 JSON strategy document. It requires no C# code and no plugin.

Engine commit used for every figure below: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

## Idea

Rather than chasing breakouts or trading moving-average crosses in choppy markets, this strategy waits for a pullback beneath the Keltner Channel middle EMA inside an established uptrend and enters on a confirmed close back above it. An ATR z-score ceiling suppresses entries during volatility spikes, and every trade is bounded by an anchored stop, a fixed R-multiple target, a breakeven stop move, a time stop, a daily realised loss breaker, a post-loss cooldown, and a notional exposure cap.

All parameters below were chosen up front before running the backtest and were not tuned afterward.

## Rules

**Trend filter (`trendOk`).** All three must hold on the closed 4h bar:

- `emaF` (`ind.ema`, 50) > `emaS` (`ind.ema`, 200)
- `adx` (`ind.adx`, 14) > 20
- `adx:plusDi` > `adx:minusDi`

**Entry (`reclaim`).** `cond.cross` (`direction: "above"`, `confirm: "barClose"`) fires when the 4h close crosses back above the Keltner Channel middle line (`ind.keltner`, EMA 20, 2 × ATR(14)).

**Volatility filter (`volOk`).** `ind.zscore` (100-bar rolling window) of `ind.atr` (14) must be `< 2`.

**Position sizing (`buy`, `act.order`).** Market buy, `onlyWhenFlat: true`, `sizing.mode: "riskPercent"` risking `1%` of the free quote balance to the initial stop at `kc:lower`, capped by both `maxNotional: 3000` USDT and `maxPercentOfBalance: 30` (30% of free USDT balance).

**Exits (`protect`, `risk.exit`).**

- Initial stop: `kc:lower` (`anchor: "level"`, offset `0 × ATR`).
- Target: `2R` (`target: { unit: "r", value: "2" }`), where `R = entry − initial stop`.
- Breakeven trail: enabled once the trade reaches `1R`, moving the stop to `entry × (1 + 0.001)` (`to: "breakeven"`, `value: "0.1"`). The 0.1% lock-in covers one side of taker fee rather than both sides.
- Time stop: `42` bars (7 days on 4h candles), closed via market order.

**Risk gates (`gates`).**

- `risk.dailyLoss`: blocks new entries for the rest of the UTC day once realised loss on the instrument reaches `2%` of free balance.
- `risk.cooldown`: blocks new entries for `6` bars (24 hours) after any losing position closes (`afterAnyClose: false`).
- `risk.exposure`: blocks new entries once net exposure reaches `3000` USDT.

**Phases.** `entry` (initial) activates all entry conditions and gates; `buy:filled` transitions to `manage` so entry logic stays idle while a position is open; `protect:closed` returns to `entry`. `repeat.enabled` is `true`.

## Parameters

| Name | Value | Meaning |
| --- | ---: | --- |
| `emaFast` | `50` | Fast trend EMA period (bars) |
| `emaSlow` | `200` | Slow trend EMA period (bars) |
| `adxMin` | `20` | Minimum ADX(14) required for trend confirmation |
| `kPeriod` | `20` | Keltner Channel middle EMA period (bars) |
| `kMult` | `2` | Keltner Channel ATR multiplier |
| `atrPeriod` | `14` | ATR period for Keltner bands and z-score (bars) |
| `volZMax` | `2` | Maximum allowed 100-bar z-score of ATR(14) |
| `riskPct` | `1` | Target risk per trade (% of free quote balance) |
| `maxNotional` | `3000` | Maximum order/exposure notional (USDT) |
| `targetR` | `2` | Take-profit target as a multiple of initial risk (R) |
| `beAfterR` | `1` | Profit threshold (R) to move stop to breakeven + 0.1% |
| `timeStop` | `42` | Time stop (bars, 7 days at 4h) |
| `dailyLossPct` | `2` | Daily realised loss circuit breaker (% of free balance) |
| `cooldownBars` | `6` | Cooldown after a losing trade (bars, 24 hours at 4h) |

## Data

Historical 4-hour spot candles for `SOL-USDT` from the public OKX REST API (`https://www.okx.com/api/v5/market/history-candles`, no API key required).

- Window: `2024-12-01` to `2026-12-01` UTC (`[start, end)` on bar open time).
- Returned series: **4,380 confirmed bars**, **0 gaps**, first bar close `2024-12-01T04:00:00Z`, last bar close `2026-12-01T00:00:00Z`.
- Timestamping: OKX returns bar open times; `fetch_data.py` adds 4 hours so every row is stamped at its close time in UTC.
- Missing bars: none observed; nothing is interpolated or filled.
- CSV distribution: the CSV is not committed to this repository. `fetch_data.py` uses only the Python standard library and fetches it directly from OKX.
- Reproducibility check: two independent runs of `fetch_data.py` produced identical bytes with SHA-256 `ba9fb8eb9af2cdeab0b622387b9ec7ad2fdf1e234d12dd6992c53131186121bf`.

Context for the window: SOL-USDT opened at `237.62` (first bar close `235.67`), peaked at `295.90`, fell to a low of `60.11` (`-79.69%` peak to trough), and closed the final bar at `72.56` (`-69.21%` buy-and-hold change across the two-year window).

## Reproduce

Run from the repository root with the .NET 10 SDK and Python 3:

```sh
dotnet build

python examples/community/165yang-sol-keltner-reclaim/fetch_data.py solusdt-4h.csv SOL-USDT 4H 2024-12-01 2026-12-01

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/165yang-sol-keltner-reclaim/instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file solusdt-4h.csv --kind bars --instrument bx-market:v2/OKX/SOL-USDT --candle-series bx-candle:v2/OKX/SOL-USDT/hour/4/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/165yang-sol-keltner-reclaim/strategy.json

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/165yang-sol-keltner-reclaim/strategy.json --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/165yang-sol-keltner-reclaim/backtest.json --output ./reports
```

Verified outputs on Windows 11 (build 26300) with .NET SDK `10.0.405`:

- `catalog check`: `Nothing here would stop a streaming read. Nothing to report.`
- `documents validate` (no catalog): `SOL Keltner Reclaim: valid (0 warnings)`
- `documents validate --catalog ./catalog`: `SOL Keltner Reclaim: valid (0 warnings)`
- Backtest writes `reports/165yang-sol-keltner-reclaim/result.json`, copied verbatim into this directory as `result.json`.

## Determinism

After deleting `./catalog` and `./reports`, the full sequence (`add-instrument`, `import-csv`, `backtest`) was executed twice from scratch:

- All six CSV artifacts (`accounts.csv`, `equity_SOL.csv`, `equity_USDT.csv`, `fills.csv`, `orders.csv`, `positions.csv`) matched byte-for-byte by SHA-256.
- Comparing the two `result.json` files recursively returned exactly three differences, all wall-clock metadata:
  - `runStarted`
  - `runFinished`
  - `elapsedSeconds` (`0.6885087` vs `0.6719075`)
- Stripping those three keys yielded identical JSON strings (`NORM_IDENTICAL: True`).
- `summary.txt` differed only on the wall-clock duration on line 3 (`0.689s` vs `0.672s`).

## Assumptions

- **Account:** OKX spot cash account, long-only, starting balance `10,000.00 USDT` (`0 SOL`), `closePositionsAtEnd: true`.
- **Fees:** `instrument.json` uses OKX regular-user spot rates: `0.0008` (0.08%) maker, `0.001` (0.10%) taker.
- **Fills:** Engine default bar-fill simulation (`bookDepth`, `partialFills`, bar volume share cap `0.1`; `boundedFills` was `0`). Market buys and time-stop market sells fill as taker; limit take-profit orders fill as maker; stop-market exits trigger at the stop price and fill as taker.
- **No random seed:** The strategy and backtest are fully deterministic.

## Result

All monetary figures are in **USDT**. Source: `result.json` (run 1).

| Figure | Value |
| --- | ---: |
| Period (UTC) | `2024-12-01T04:00:00Z` to `2026-12-01T00:00:00Z` |
| Bars processed | `4,380` |
| Orders / fills | `53` / `34` (`34` filled, `19` canceled; `30` taker, `4` maker) |
| Positions | `17` (all closed, `0` open) |
| Winners / losers | `5` / `12` (`29.41%` win rate) |
| Starting balance | `10,000.00` |
| Ending balance | `9,784.15363961` |
| Net P&L (after fees) | `-215.84636039` (`-2.16%`) |
| Total commissions paid | `71.04091658` |
| Maximum drawdown | `735.12384758` (`6.99%`) |
| Sharpe / Sortino ratio | `-0.21` / `-0.30` |
| Profit factor | `0.79` (`0.7924`) |
| Expectancy per trade | `-12.70` (`-12.6968`) |
| Average winner / average loser | `164.75` / `-86.63` (payoff ratio `1.90`) |
| Largest winner / largest loser | `203.16` / `-113.16` |
| Longest losing streak | `7` trades |
| Entry notional (min / avg / max) | `935.36` / `2,146.75` / `2,990.42` |
| Average holding duration | `3d 08h 42m 21s` |

Exit breakdown (from `positions.csv` and `orders.csv`):

- **Limit target (`2R`):** `4` trades (all filled as Maker; net P&L `+195.05` to `+203.16` USDT).
- **Stop-market (`stop`):** `11` trades — `9` initial stops anchored at `kc:lower` (net P&L `-90.40` to `-113.16` USDT) and `2` breakeven-trailed stops filled at `+0.10%` above entry (net P&L `-1.47` and `-2.41` USDT after round-trip taker fees).
- **Time stop (`market`, 42 bars / 7 days):** `2` trades (`-81.73` and `+28.05` USDT).
- The `protect` node issued `7` `OrderUpdated` stop modifications during the run, confirming the `1R` breakeven trail activated on 7 of the 17 trades.

This is a modest negative result (`-2.16%`, `6.99%` max drawdown) during a two-year SOL-USDT drawdown of `-69.21%`. The risk gates and trend filter kept capital mostly sidelined and bounded per-trade losses near the configured 1% target (`~100 USDT` on initial stops), though the win rate (`29.41%`) was too low relative to the `1.90` payoff ratio to overcome fees and whipsaws.

## Limitations

- Single instrument (`SOL-USDT` spot) and single two-year window (`2024-12-01` to `2026-12-01`).
- Parameters were fixed prior to running and were not validated out of sample or across parameter sweeps.
- Sample size is small (`17` closed positions), which limits statistical confidence in the win rate, profit factor, and Sharpe ratio.
- Simulated stop-market orders fill at their trigger price without gap slippage; live fills during fast sell-offs can execute worse.
- Breakeven lock-in (`0.1%`) does not fully cover round-trip taker fees (`0.2%`), leaving trailed stops slightly negative net of fees.

## Disclaimer

This strategy is an educational backtest example submitted for the BYTEX hackathon and is not financial or investment advice.
