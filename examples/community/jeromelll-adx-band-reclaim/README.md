# jeromelll-adx-band-reclaim

An ADX-gated mean-reversion strategy that buys the reclaim of a high-volume lower-band
washout only while the market is quiet. JSON strategy document, no plugin or C# build needed.

## Idea

A close below the lower Bollinger band on above-average volume with RSI in washout territory
marks a forced selling flush. Chasing that flush lower is dangerous in a trend, so the
strategy first requires ADX below 25 to confirm the market is ranging, then waits for price
to **reclaim** the lower band instead of buying the low itself. The washout is remembered by a
latch (`flow.latch`) so the entry needs a prior flush and a later recovery, not just a close
near the band. Risk is fixed before entry, and the target is a fixed R multiple so the trade
does not depend on the middle band staying at the same distance.

## Market and timeframe

- **Backtest market:** `bx-market:v2/SIM/BTCUSDT` on the simulated venue `SIM`, cash account,
  1-minute bars from the repository's deterministic sample generator.
- **Intended deployment:** range-bound liquid crypto markets (BTC/ETH class) on 5–15 minute
  candles. The 1-minute sample is what the repository ships; it is not a claim that 1-minute
  trading is fee-efficient.

## Rules

| Step | Rule |
|---|---|
| Regime filter | ADX(14) < 25 at the entry bar. |
| Washout arm | Close < lower Bollinger band (20, 2) **and** RSI(14) < 35 **and** volume z-score(50) ≥ 1. Latch turns on (`flow.latch`). |
| Latch reset | Close > middle Bollinger band, or returning to the entry phase after a closed trade. |
| Trigger | While latched and ranging, close crosses back above the lower Bollinger band (`cond.cross`, `barClose`). |
| Entry | Market buy, only when flat. |
| Stop | 5 × ATR(14) below the fill (`risk.exit`, `anchor = entry`, unit ATR). |
| Target | 2R (`risk.exit`, `target.unit = r`). |
| Trail | Stop moves to breakeven once the trade is 1R in profit. |
| Time stop | Close the position after 240 bars (4 hours on 1-minute bars). |
| Cooldown | No entry for 120 bars after any position closes (`risk.cooldown`, `afterAnyClose`). |
| Daily loss brake | No entries once the UTC day's realised loss reaches 2% of free balance (`risk.dailyLoss`). |
| Position size | Risk 0.5% of free equity per trade, sized from the entry-to-stop distance (`sizing.mode = riskPercent`). |

The 5 ATR stop is chosen from friction, not fitted to the sample: on BTC-scale 1-minute bars
ATR(14) is about 0.2–0.3% of price while a round trip pays 0.2% commission (0.1% per fill in
`SIM`). A tighter 1.5–2 ATR stop would let commission consume roughly half of every R; the
5 ATR stop puts the stop near 0.7–1% of price, so fees stay a minority of the risk unit and
0.5% risk implies about 0.7× equity notional inside a cash account. The 120-bar cooldown and
240-bar time stop deliberately keep turnover low for the same reason.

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
  --document examples/community/jeromelll-adx-band-reclaim/strategy.json --catalog ./catalog

# 3. Run the backtest.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jeromelll-adx-band-reclaim/backtest.json --output ./reports
```

The run writes `reports/jeromelll-adx-band-reclaim/result.json`. It is deterministic: a rerun
gives the same figures below (only the wall-clock fields `runStarted`, `runFinished` and
`elapsedSeconds` in `result.json` differ).

## Result

Engine commit `0cc833d`, .NET SDK 10.0.405, macOS arm64. Account: `SIM` cash, starting
balance 100,000 USDT, 0.1% fee per fill, 20,000 one-minute bars
(2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z).

| Figure | Value |
|---|---:|
| Starting equity | 100,000.00 USDT |
| Final marked equity (`equityCurves.USDT` last point) | 107,294.05 USDT |
| Return on equity | +7.29% |
| Max drawdown | 1,613.15 USDT (1.59%) |
| Positions | 27 (26 closed, 1 open at the end) |
| Winners / losers | 17 / 9 (65.4% win rate) |
| Average winner / average loser | +668.00 / −474.46 USDT |
| Largest winner / largest loser | +942.23 / −665.34 USDT |
| Profit factor / expectancy | 2.66 / +272.53 USDT per trade |
| Commissions | 3,656.81 USDT |
| Orders / fills | 91 / 130 |
| Average holding time | 2 h 50 m |
| Exit reasons | 10 targets, 10 time stops, 6 stops, 1 open |

`summary.txt` reports the USDT row ending at 34,492.85 because that is cash after buying BTC;
the other 0.769075 BTC is marked at the last close, giving the 107,294.05 USDT total equity
above. `result.json` also carries the full equity curve, orders, fills and positions.

## Dataset and assumptions

- **Generator:** `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000`.
  It writes `TestData.BtcUsdt()` (`SIM/BTCUSDT`, price precision 2, size precision 6,
  maker = taker = 0.1%) and `TestData.RandomWalkBars(..., count: 20000, startPrice: 50000,
  seed: 7)`.
- **Bar path:** seeded random walk: per bar `drift = (U − 0.48) × price × 0.002`,
  `close = max(1, open + drift)`, high/low add up to 0.1% noise, volume `1 + U × 10`.
  The `−0.48` centre gives a slight positive drift (about +0.004% per bar), so long
  strategies have a tailwind in this sample. Do not read the return as evidence of live
  alpha.
- **Execution model:** `SIM` simulated venue, cash account, market orders, 0.1% commission
  per fill, participation limit `barVolumeShare = 0.1` (fills bounded by bar volume), no
  leverage, no funding. Engine defaults are used for slippage and bar replay.
- **Parameters:** defaults in `strategy.json` are the values used; no grid search is
  reported. The README gives the design reason for each default so a reviewer can vary them
  through `parameterOverrides` in `backtest.json` if desired.

## Limitations

- A single 20,000-bar synthetic random walk is not a validation set. The positive return is
  partly the generator's upward drift, and 10 of the 26 closed trades exited on the 240-bar
  time stop. A real test needs venue candles, trending and ranging regimes, and out-of-sample
  dates.
- Long-only: the document does not short, and it does not scale out or pyramid.
- A gap through the stop fills at the next available price, not at the stop level; the
  fixed-R sizing assumes the stop is honoured near its level.
- The washout/reclaim sequence fires rarely (27 positions over 14 days of 1-minute bars),
  so the sample is small; a shorter cooldown would add trades and also commission drag.
