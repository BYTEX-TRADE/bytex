# jeromelll-donchian-breakout-atr

A Donchian channel breakout with a volume surge filter and a volatility-based exit. JSON
strategy document, no plugin or C# build needed.

## Idea

The Donchian channel is the classic breakout level: the highest high of the last N bars. The
detail that matters is that **the current bar is excluded** from the window. With the current
bar inside the channel, its own high *is* the upper band, so "the close crossed above the upper
band" can never be true and the strategy never trades. Excluding the current bar makes the band
a level the bar can actually break. The breakout is then confirmed by a volume z-score surge,
so a breakout on thin liquidity is not treated as a breakout.

## Market and timeframe

- **Backtest market:** `bx-market:v2/SIM/BTCUSDT` on the simulated venue `SIM`, cash account,
  1-minute bars from the repository's deterministic sample generator.
- **Intended deployment:** liquid crypto perpetual/spot markets (BTC/ETH class) on 5–15 minute
  candles, where a 0.2% round-trip taker fee is small next to a multi-ATR stop. The 1-minute
  sample is what the repository ships; it is not a claim that 1-minute trading is fee-efficient.

## Rules

| Step | Rule |
|---|---|
| Level | Donchian high/low of the last `lookback` (50) bars, **current bar excluded** (`level.range`, `excludeCurrent: true`). |
| Trigger | Close crosses above that high at bar close (`cond.cross`, `barClose`). |
| Volume gate | Volume z-score over 50 bars ≥ 1.0. |
| Entry | Market buy, only when flat. |
| Stop | 4 × ATR(14) below the fill (`risk.exit`, `anchor = entry`, unit ATR). |
| Target | 3R (`risk.exit`, `target.unit = r`). |
| Trail | After 1R in profit the stop trails 3 ATR behind price (`risk.exit`, `trail.to = atr`). |
| Time stop | Close the position after 240 bars (4 hours on 1-minute bars). |
| Cooldown | No entry for 120 bars after any position closes (`risk.cooldown`, `afterAnyClose`). |
| Daily loss brake | No entries once the UTC day's realised loss reaches 2% of free balance (`risk.dailyLoss`). |
| Position size | Risk 0.5% of free equity per trade, sized from the entry-to-stop distance (`sizing.mode = riskPercent`). |

Why a **4 ATR** stop: on BTC-scale 1-minute bars ATR(14) is roughly 0.2–0.3% of price while a
round trip pays 0.2% commission (0.1% per fill in `SIM`). A 1.5–2 ATR stop would make commission
about half of each R, so the strategy could be right on direction and still lose money on fees.
The 4 ATR stop puts the stop near 0.5–0.7% of price, keeps fees a minority of the risk unit, and
makes 0.5% risk work inside a cash account without leverage. The 120-bar cooldown and 240-bar
time stop do the same job from the turnover side.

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
  --document examples/community/jeromelll-donchian-breakout-atr/strategy.json --catalog ./catalog

# 3. Run the backtest.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jeromelll-donchian-breakout-atr/backtest.json --output ./reports
```

The run writes `reports/jeromelll-donchian-breakout-atr/result.json`. It is deterministic: a
rerun gives the same figures below (only the wall-clock fields `runStarted`, `runFinished` and
`elapsedSeconds` in `result.json` differ).

## Result

Engine commit `0cc833d`, .NET SDK 10.0.405, macOS arm64. Account: `SIM` cash, starting
balance 100,000 USDT, 0.1% fee per fill, 20,000 one-minute bars
(2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z).

| Figure | Value |
|---|---:|
| Starting equity | 100,000.00 USDT |
| Final marked equity (`equityCurves.USDT` last point) | 109,882.85 USDT |
| Return on equity | +9.88% |
| Max drawdown | 2,926.72 USDT (2.85%) |
| Positions | 44 (all closed) |
| Winners / losers | 34 / 10 (77.3% win rate) |
| Average winner / average loser | +472.04 / −616.64 USDT |
| Largest winner / largest loser | +1,374.62 / −699.81 USDT |
| Profit factor / expectancy | 2.60 / +224.61 USDT per trade |
| Commissions | 7,544.05 USDT |
| Orders / fills | 137 / 217 |
| Average holding time | 2 h 33 m 15 s |
| Exit reasons | 37 trailing stops, 5 time stops, 2 targets |

`summary.txt` reports the USDT row ending at 109,882.85 with no open BTC position at the end of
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
  partly the generator's upward drift, and a long-only breakout system benefits mechanically
  from that drift. A real test needs venue candles, at least one trending and one ranging
  regime, and out-of-sample dates.
- Long-only: a symmetric short branch (breakdown below the excluded-current channel low) is the
  obvious counterpart and is not implemented.
- 37 of the 44 exits are trailing stops, so the strategy lives or dies on the ATR trail
  distance; 3 ATR is a parameter, not a fact, and it was not optimised.
- Breakouts on a 50-bar window are infrequent by construction; a shorter window trades more and
  pays more commission.
