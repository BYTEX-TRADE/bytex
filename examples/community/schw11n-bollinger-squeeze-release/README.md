# Bollinger squeeze release

Community strategy entry for the Bytex Open-Source Trading Engine Hackathon
(DoraHacks), by **Schw11n**. A JSON strategy document (Engine strategy
document format, schema 2.0) — no C# and no engine changes.

## Trading idea

Volatility expansion after compression is where trend moves start; breakouts
that happen while volatility is already stretched tend to be late. This
strategy buys the *release* of a Bollinger squeeze — a close through the
upper band while band width is already expanding — and refuses the trade
once band width is stretched relative to its own recent history. Exits are
managed by an ATR stop and an ATR trail, not by a fixed target, so a
position that works is allowed to run.

It is distinct from the shipped examples and the other community entries:

- Not a highest-high/range breakout (no Donchian/range level): the trigger is
  a close through a standard-deviation band.
- Not a Keltner/EMA-band breakout: the band is volatility (standard
  deviation), and the gate is the *change* in band width, not an EMA midline.
- The timing philosophy is the inverse of a compression-state squeeze entry:
  instead of requiring width to sit at a low z-score for several bars before
  the break, it requires width to be *expanding now* (positive 5-bar width
  slope) and refuses entries when the width z-score is already high — it
  buys early expansion and declines late, stretched moves.
- The z-score is applied to **band width** (a volatility state variable) as a
  late-entry refusal, not to price for mean reversion.
- Exits are an ATR stop plus an ATR trail armed after 1R plus a 12-hour time
  stop — not a fixed R target and not a channel-midline exit.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated spot BTC/USDT).
- Input: 1-minute bars, `last` price, evaluated on bar close.
- Long only, one position at a time, cash account. No shorting, no leverage,
  no pyramiding.

## Entry conditions (all must hold on the same bar close)

1. **Breakout** — close crosses above the upper Bollinger band
   (period 20, k = 2), judged on the bar close.
2. **Expansion** — Bollinger band width is rising: 5-bar slope of width > 0.
3. **Momentum** — MACD(12, 26, 9) histogram > 0.
4. **Money flow** — MFI(14) > 55.
5. **Not late** — z-score of band width over 50 bars < 1.0, so the move is
   not already a stretched volatility extreme.
6. **Risk gates** — no entry within 30 bars after a losing close
   (cooldown), no entry after the day's realised loss reaches 2% of the free
   balance (daily loss limit), and fewer than 1 open position.

## Exit conditions (whichever comes first)

- **Stop** — 1.8 × ATR(14) below the fill price.
- **Trail** — after the trade is 1R in profit, the stop trails 2.2 × ATR
  behind the close (never loosens).
- **Time stop** — position closed after 720 bars (12 hours on 1-minute
  bars), so a stale position cannot sit through a full session.
- No fixed profit target and no midline exit: on 1-minute bars a midline
  failure exit churned the account (see "Design notes"), so the stop cuts
  failures and the trail manages winners.

## Position sizing and risk rules

- Sizing mode `riskPercent`: risk **0.75%** of the balance to the initial
  ATR stop, computed from the stop price wired into the order node
  (`close − 1.8 × ATR`).
- Hard ceiling: `maxPercentOfBalance` **20** — no single position may exceed
  20% of the free quote balance, however near the stop is.
- `onlyWhenFlat` plus the max-positions gate: at most one open position.
- Daily loss limit 2% of free balance and a 30-bar post-loss cooldown are
  part of the document, not external discipline.

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `bbPeriod` | 20 | Bollinger period (bars) |
| `bbK` | 2 | Band width in standard deviations |
| `widthZPeriod` | 50 | Band-width z-score lookback (bars) |
| `widthZMax` | 1.0 | Refuse entry at/above this width z-score |
| `mfiPeriod` | 14 | MFI period (bars) |
| `mfiMin` | 55 | Minimum MFI to enter |
| `atrPeriod` | 14 | ATR period (bars) |
| `stopAtr` | 1.8 | Initial stop distance (× ATR) |
| `trailAtr` | 2.2 | Trailing stop distance (× ATR) |
| `riskPct` | 0.75 | Risk per trade (% of balance to stop) |

Fixed in the document: MACD 12/26/9, width-slope lookback 5 bars, cooldown
30 bars, daily loss limit 2%, time stop 720 bars, balance ceiling 20%.

## Design notes (what the first real run changed)

The first version of this document exited on a close back below the band
middle. On the 20,000-bar sample catalog that exit churned: 175 closed
positions averaging 23 minutes, 68,549 USDT of fees, −4.89% PnL — the
round-trip fee (0.2% of a ceiling-sized position) swamped the small gross
edge of each short trade. Two changes fixed the economics, and both are in
the shipped document:

- The midline failure exit was removed. Failures are cut by the 1.8 × ATR
  stop; winners are managed by the trail; the time stop was lengthened
  from 360 to 720 bars so the trail has room to work on 1-minute noise.
- `widthZMax` was tightened from 1.5 to 1.0, refusing more stretched
  entries.

Parameter changes were made one at a time against the same catalog; the
figures below are the engine's output for the shipped document, not a
hand-picked best-of-many (intermediate runs are summarised in the PR
description). `result.json` was never edited by hand.

## Data and reproduction

The reported run uses the engine's deterministic sample catalog: the
simulated SIM BTCUSDT instrument (maker/taker fee 0.1% in the instrument
definition) and 20,000 seeded random-walk 1-minute bars starting at
50,000 USDT on 2025-01-01 (generator seed 7, `TestData.RandomWalkBars`).
No subscription or download is needed; the same seed regenerates the same
bars on every machine. Starting balances: 1,000,000 USDT and 10 BTC, cash
account, simulated fills. Currency of all reported figures: USDT.
Engine commit: `a0e400c` (BYTEX-TRADE/bytex, .NET SDK 10.0.405).

From the repository root:

```sh
# 1. Build (requires the .NET 10 SDK)
dotnet build

# 2. Write the deterministic sample catalog (20,000 bars, seed 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 3. Validate the strategy document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/schw11n-bollinger-squeeze-release/strategy.json --catalog ./catalog

# 4. Run the backtest; the engine writes reports/schw11n-bollinger-squeeze-release/result.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/schw11n-bollinger-squeeze-release/backtest.json --output ./reports
```

`result.json` in this directory is the engine's JSON result from step 4.
Rerunning steps 2–4 reproduces the figures below exactly (the engine is
deterministic).

## Results

20,000-bar run (`result.json` in this directory; period
2025-01-01T00:01Z → 2025-01-14T21:20Z):

| Figure | Value (USDT unless stated) |
| --- | --- |
| Fills | 295 |
| Orders | 151 |
| Positions (closed / open at end) | 25 / 1 |
| Win rate | 88.0% (22 winners, 3 losers) |
| Average winner / average loser | +3,895.47 / −670.99 |
| Largest winner / largest loser | +8,076.80 / −1,299.07 |
| Realised PnL | +83,481.23 |
| Unrealised PnL (open position) | +2,449.68 |
| Total PnL | +85,930.91 (+8.59% of starting USDT) |
| Fees / commissions | 10,755.53 |
| Max drawdown | 5,009.69 (0.48%) |
| Profit factor | 42.57 |
| Average position duration | 12:03:53 |
| Ending balances | 893,116.19 USDT and 12.04 BTC (started 1,000,000 USDT and 10 BTC) |

Secondary check on the 5,000-bar prefix of the same catalog (same
document, catalog regenerated with `write-sample-catalog ./catalog5k 5000`):
6 closed positions, win rate 83.3%, PnL +21,727.27 USDT (+2.17%), fees
2,659.90, max drawdown 0.43% — the same behaviour on the shorter window,
not an artefact of the full 20,000 bars.

Honest caveat: the sample catalog is a seeded random walk with a strong
upward drift (50,000 → ~94,600 over the window), so a long-only strategy
that holds positions for hours captures a large share of that drift; the
high win rate says more about the series than about live-market edge. The
run evidences that the document validates, trades, and respects its
stop/trail/time-stop/cooldown rules end to end, with fees and drawdown
kept small relative to the drift captured. It is not evidence of an edge
on live markets.

## AI disclosure

This strategy document and README were drafted with AI assistance. The
validator and backtests were run and checked by the participant before
submission; the figures above are the engine's own output from the
commands in this README.
