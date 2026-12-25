# jeromelll-squeeze-thrust

A volatility-squeeze release strategy with a volume-thrust gate, a positive-slope regime
filter, and friction-aware risk sizing. JSON strategy document, no plugin or C# build needed.

## Idea

Volatility contracts before it expands. A Bollinger band narrower than its Keltner channel
means recent closes are compressed relative to their average headline range. When that
compression breaks with an outsized volume print and the regression channel still slopes up,
the release is more likely to be the start of a directional move than a one-bar noise spike.
The strategy buys that release and immediately defines the loss before it can become large.

## Market and timeframe

- **Backtest market:** `bx-market:v2/SIM/BTCUSDT` on the engine's simulated venue `SIM`, cash
  account, 1-minute bars from the repository's deterministic sample generator.
- **Intended deployment:** liquid crypto perpetual/spot markets (BTC/ETH class) on 5–15 minute
  candles, where a 0.2% round-trip taker fee is small relative to a multi-ATR stop. The
  1-minute sample is the data the repository ships; it is not a claim that 1-minute trading
  is fee-efficient.

## Rules

| Step | Rule |
|---|---|
| Regime | Regression channel of closes over `slopePeriod` bars has a positive slope. |
| Compression | Bollinger width (20, 2) is below Keltner width (20, 1.5 × ATR(10)) on the previous bar (`flow.delay` of 1 bar). |
| Volume thrust | Volume z-score over 50 bars is ≥ 1.5. |
| Trigger | Close crosses above the upper Bollinger band at bar close (`cond.cross`, `barClose`). |
| Entry | Market buy, only when flat. |
| Stop | 5 × ATR(14) below the fill (`risk.exit`, `anchor = entry`, unit ATR). |
| Target | 2R (`risk.exit`, `target.unit = r`). |
| Trail | Stop moves to breakeven once the trade is 1R in profit. |
| Time stop | Close the position after 180 bars (3 hours on 1-minute bars). |
| Cooldown | No entry for 60 bars after any position closes (`risk.cooldown`, `afterAnyClose`). |
| Daily loss brake | No entries once the UTC day's realised loss reaches 2% of free balance (`risk.dailyLoss`). |
| Position size | Risk 0.5% of free equity per trade, sized from the entry-to-stop distance (`sizing.mode = riskPercent`). |

Why a **5 ATR** stop rather than the common 1.5–2 ATR: on BTC-scale 1-minute bars ATR(14) is
roughly 0.2–0.3% of price, while a round trip pays 0.2% in commissions (0.1% per fill in
`SIM`). A 1.5 ATR stop would make commission about half of each R, so the strategy could be
right on direction and still lose money on fees. The 5 ATR stop puts the stop near 0.7–1% of
price, keeping fees a minority of the risk unit, and 0.5% risk then implies roughly 0.7×
equity notional, which fits inside a cash account without leverage.

## Files

- `strategy.json` — the version 2 strategy document.
- `backtest.json` — the exact engine backtest configuration used for `result.json`.
- `result.json` — the engine's JSON result from that configuration.

## Reproduce

Run from the repository root. The sample generator creates the instrument and 20,000
deterministic 1-minute bars (`seed = 7`, start price 50,000, timestamps from
2025-01-01T00:01:00Z). No external data or network access is needed.

```bash
# 1. Generate the sample catalog (uses examples/Bytex.Examples TestData.RandomWalkBars).
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate the strategy document against the catalog.
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/jeromelll-squeeze-thrust/strategy.json --catalog ./catalog

# 3. Run the backtest.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jeromelll-squeeze-thrust/backtest.json --output ./reports
```

The run writes `reports/jeromelll-squeeze-thrust/result.json`. It is deterministic: a rerun
gives the same figures below (only the wall-clock fields `runStarted`, `runFinished` and
`elapsedSeconds` in `result.json` differ).

## Result

Engine commit `0cc833d`, .NET SDK 10.0.405, macOS arm64. Account: `SIM` cash, starting
balance 100,000 USDT, 0.1% fee per fill, 20,000 one-minute bars
(2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z).

| Figure | Value |
|---|---:|
| Starting equity | 100,000.00 USDT |
| Final marked equity (`equityCurves.USDT` last point) | 104,797.81 USDT |
| Return on equity | +4.80% |
| Max drawdown | 1,247.47 USDT (1.19%) |
| Positions | 19 (18 closed, 1 open at the end) |
| Winners / losers | 14 / 4 (77.8% win rate) |
| Average winner / average loser | +428.29 / −433.78 USDT |
| Profit factor / expectancy | 3.46 / +236.72 USDT per trade |
| Commissions | 2,432.01 USDT |
| Orders / fills | 70 / 65 |
| Average holding time | 2 h 43 m 20 s |
| Exit reasons | 13 time stops, 3 targets, 2 stops, 1 open |

`summary.txt` reports the USDT row ending at 41,182.20 because that is cash after buying BTC;
the other 0.672038 BTC is marked at the last close, giving the 104,797.81 USDT total equity
above. `result.json` also carries the full equity curve, orders, fills and positions.

## Dataset and assumptions

- **Generator:** `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`.
  It writes `TestData.BtcUsdt()` (`SIM/BTCUSDT`, price precision 2, size precision 6,
  maker = taker = 0.1%) and `TestData.RandomWalkBars(..., count: 20000, startPrice: 50000,
  seed: 7)`.
- **Bar path:** seeded random walk: per bar `drift = (U − 0.48) × price × 0.002`,
  `close = max(1, open + drift)`, high/low add up to 0.1% noise, volume
  `1 + U × 10`. The `−0.48` centre gives a slight positive drift (about +0.004% per bar),
  so trend-following long strategies have a tailwind in this sample. Do not read the return
  as evidence of live alpha.
- **Execution model:** `SIM` simulated venue, cash account, market orders, 0.1% commission
  per fill, participation limit `barVolumeShare = 0.1` (fills bounded by bar volume), no
  leverage, no funding. Engine defaults are used for slippage and bar replay.
- **Parameters:** defaults in `strategy.json` are the values used; no grid search is
  reported. The README states the design reason for each default so a reviewer can vary
  them through `parameterOverrides` in `backtest.json` if desired.

## Limitations

- A single 20,000-bar synthetic path is not a validation set. The positive return is partly
  the generator's upward drift, and the 77.8% win rate is helped by the 180-bar time stop
  taking many small gains before the 2R target. A real test needs venue candles, multiple
  market regimes and out-of-sample dates.
- Long-only: the document does not short. A production version should add a symmetric short
  branch and venue-specific tick/price precision checks.
- The time stop reads bar count; on illiquid instruments or gaps the exit price can differ
  materially from the last close used for sizing.
- The daily loss brake and cooldown reduce turnover but do not model venue maintenance,
  funding or borrow costs.
