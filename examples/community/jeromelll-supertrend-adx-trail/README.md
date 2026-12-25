# jeromelll-supertrend-adx-trail

A trend strategy that only trades when a volatility band and a directional-strength filter agree:
the Supertrend direction gives the signal, ADX gives the permission, and the ATR trail gives the
exit. JSON strategy document, no plugin or C# build needed.

## Idea

A Supertrend flip is a statement about volatility: it says price has broken a band that was built
from the market's own recent range. On its own it fires in chop, where the band is narrow and
flips are noise. The filter here is ADX: with ADX(14) at or above 25 the market has a directional
character, and a Supertrend flip in such a market is worth following. Once the trade is 1R in
profit the stop is trailed 4 ATR behind price, so the position is protected by the same volatility
measure that produced the signal.

## Market and timeframe

- **Backtest market:** `bx-market:v2/SIM/BTCUSDT` on the simulated venue `SIM`, cash account,
  1-minute bars from the repository's deterministic sample generator.
- **Intended deployment:** liquid crypto perpetual/spot markets (BTC/ETH class) on 5–15 minute
  candles, where a 0.2% round-trip taker fee is small next to a multi-ATR stop. The 1-minute
  sample is what the repository ships; it is not a claim that 1-minute trading is fee-efficient.

## Rules

| Step | Rule |
|---|---|
| Signal | Supertrend(10, 3) direction > 0 (band flipped up). |
| Regime | ADX(14) ≥ 25 at the same bar. |
| Entry | Market buy, only when flat. |
| Stop | 5 × ATR(14) below the fill (`risk.exit`, `anchor = entry`, unit ATR). |
| Target | 3R (`risk.exit`, `target.unit = r`). |
| Trail | After 1R in profit, the stop trails 4 ATR behind price (`risk.exit`, `trail.to = atr`). |
| Time stop | Close the position after 300 bars (5 hours on 1-minute bars). |
| Cooldown | No entry for 180 bars after any position closes (`risk.cooldown`, `afterAnyClose`). |
| Daily loss brake | No entries once the UTC day's realised loss reaches 2% of free balance (`risk.dailyLoss`). |
| Position size | Risk 0.5% of free equity per trade, sized from the entry-to-stop distance (`sizing.mode = riskPercent`). |

Why a **5 ATR** stop and a **180-bar** cooldown: on BTC-scale 1-minute bars ATR(14) is roughly
0.2–0.3% of price while a round trip pays 0.2% commission (0.1% per fill in `SIM`). A 1.5–2 ATR
stop would let commission consume about half of each R. The 5 ATR stop keeps fees a minority of
the risk unit and makes 0.5% risk work inside a cash account without leverage, and the long
cooldown keeps the trade count near one per four hours so the fee drag stays small.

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
  --document examples/community/jeromelll-supertrend-adx-trail/strategy.json --catalog ./catalog

# 3. Run the backtest.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jeromelll-supertrend-adx-trail/backtest.json --output ./reports
```

The run writes `reports/jeromelll-supertrend-adx-trail/result.json`. It is deterministic: a rerun
gives the same figures below (only the wall-clock fields `runStarted`, `runFinished` and
`elapsedSeconds` in `result.json` differ).

## Result

Engine commit `0cc833d`, .NET SDK 10.0.405, macOS arm64. Account: `SIM` cash, starting
balance 100,000 USDT, 0.1% fee per fill, 20,000 one-minute bars
(2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z).

| Figure | Value |
|---|---:|
| Starting equity | 100,000.00 USDT |
| Final marked equity (`equityCurves.USDT` last point) | 118,192.88 USDT |
| Return on equity | +18.19% |
| Max drawdown | 1,835.60 USDT (1.65%) |
| Positions | 45 (all closed) |
| Winners / losers | 36 / 9 (80.0% win rate) |
| Average winner / average loser | +650.96 / −582.43 USDT |
| Largest winner / largest loser | +1,601.79 / −745.97 USDT |
| Profit factor / expectancy | 4.47 / +404.29 USDT per trade |
| Commissions | 6,443.44 USDT |
| Orders / fills | 150 / 205 |
| Average holding time | 3 h 36 m 04 s |
| Exit reasons | 24 trailing stops, 15 time stops, 6 targets |

`summary.txt` reports the USDT row ending at 118,192.88 with no open BTC position at the end of
the run, so cash and equity agree here. `result.json` also carries the full equity curve,
orders, fills and positions.

## Dataset and assumptions

- **Generator:** `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`.
  It writes `TestData.BtcUsdt()` (`SIM/BTCUSDT`, price precision 2, size precision 6,
  maker = taker = 0.1%) and `TestData.RandomWalkBars(..., count: 20000, startPrice: 50000,
  seed: 7)`.
- **Bar path:** seeded random walk: per bar `drift = (U − 0.48) × price × 0.002`,
  `close = max(1, open + drift)`, high/low add up to 0.1% noise, volume `1 + U × 10`.
  The `−0.48` centre gives a slight positive drift (about +0.004% per bar), so long trend
  strategies have a tailwind in this sample. Do not read the return as evidence of live alpha.
- **Execution model:** `SIM` simulated venue, cash account, market orders, 0.1% commission
  per fill, participation limit `barVolumeShare = 0.1` (fills bounded by bar volume), no
  leverage, no funding. Engine defaults are used for slippage and bar replay.
- **Parameters:** defaults in `strategy.json` are the values used; no grid search is
  reported. The README gives the design reason for each default so a reviewer can vary them
  through `parameterOverrides` in `backtest.json` if desired.

## Limitations

- A single 20,000-bar synthetic random walk is not a validation set. The positive return is
  partly the generator's upward drift, and a long-only trailing-stop strategy benefits
  mechanically from that drift. A real test needs venue candles, at least one trending and one
  ranging regime, and out-of-sample dates.
- Long-only: the document does not short. A production version should add a symmetric short
  branch, since the Supertrend filter itself is direction-agnostic.
- The ATR trail is a volatility trail, not a structure trail; it can give back a large part of a
  move in a fast reversal.
- 80% win rate with a 3R target is the expected shape for a trailing-stop trend system — many
  small wins and a few large losers — and the 9 losers above cost as much as the average winner
  earned. Position sizing, not the win rate, is what carries this strategy.
