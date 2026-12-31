# Free-roll ratchet breakout

A trend-continuation breakout where **the position has to earn its risk back**.
The trade opens at full risk, banks half of it at 2R, and from that point on the
remainder is a *free roll*: the stop sits above the entry and trails behind the
close by 2 ATR until the market takes it out.

Most stop-loss strategies are one decision at entry and one at exit. This one
is a **three-step risk ladder** written with the document runtime's own risk
and action nodes (`risk.exit`, `act.scaleOut`, `cond.once`), not a signal
mash-up:

1. **Open** — 1% of balance at risk, stop 1.5 ATR below the fill, never more
   than 10% of the balance in notional.
2. **Bank** — at +2R, sell half at market (`act.scaleOut`, 50%) and never sell
   half twice (`cond.once`; the latch resets only when the next position opens).
3. **Roll** — from +2R the stop trails 2 ATR behind the bar close and never
   loosens (`risk.exit` trail), plus a 360-bar time stop on the runner.

At +2R the close is 3 ATR above entry, so the trail placed 2 ATR behind it sits
at +1 ATR — about +0.67R above the entry and above the level the first half was
banked at. A stopped-out runner therefore still finishes the trade positive,
which is what "free roll" means here.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (spot, USDT quote), one-minute bars
  (`last`, provider).
- Data: the examples project's synthetic catalog — **5,000 one-minute bars**
  from the seeded random walk in `examples/Bytex.Examples/TestData.cs`
  (seed 7, start price 50,000, 2025-01-01 00:01 UTC → 2025-01-04 11:20 UTC).
  Synthetic data means the figures below describe **the engine run, not a
  market edge**; the same document runs live on a real venue once retargeted.
- Starting balances: 1,000,000 USDT and 10 BTC, cash account on SIM.
  Maker and taker fee 0.1% each, per the test instrument definition.
- Backtest only. No venue account, no API key, no live orders.

## Entry — one long signal, three filters

Evaluated on the close of each minute bar, only when flat:

1. **Breakout** (`cond.cross`, `above`, bar close): the close crosses above the
   highest high of the previous `breakoutLookback` (55) bars —
   `level.range` with `excludeCurrent: true`.
2. **Trend** (`cond.compare`, `gt`): EMA(20) is above EMA(100).
3. **Participation** (`cond.compare`, `gte`): the volume of the bar has a
   z-score of at least `volZMin` (0.5) against its last 20 bars
   (`ind.zscore` on the bar's volume) — the breakout has to come with volume.
4. **Cooldown** (`risk.cooldown`, 60 bars): no entry for 60 bars after a
   losing position closes.

## Position sizing and risk

- `act.order`, market buy, `riskPercent` sizing: 1% of the balance is risked
  against the stop distance, with the stop wired to
  `close − stopAtr × ATR(14)` (1.5 ATR).
- `maxPercentOfBalance` = 10% caps the notional. On this one-minute series a
  1.5 ATR stop is about 0.35–0.4% of price, so 1% risk would ask for far more
  than the balance; the cap is the ceiling that actually binds. The
  `riskPercent` rule is still there for the day volatility widens the stop
  enough that 1% of the balance is smaller than 10% of it. The result file
  records the cap on every entry (`sizing capped` in `decisions.jsonl`).
- A stop-out therefore costs about 0.04–0.06% of the balance, and the 20% cap
  is never exceeded.

## Exit ladder

| Stage | Trigger | Action |
|---|---|---|
| Stop | always | `risk.exit`: stop at the entry-bar `close − 1.5 ATR` (level anchor) |
| Scale-out | `protect:rMultiple >= 2` once per position | `act.scaleOut` 50% at market, reduce-only |
| Trail | same +2R | `risk.exit` trail: 2 ATR behind the close, only tightens |
| Time stop | 360 bars in position | `risk.exit` closes the position |

`protect:rMultiple` is the exit node's own profit-in-R measured from the
original risk (the entry-to-stop distance), so the scale-out and the trail
start from the same number even after the stop has moved.

## Parameters

All are document parameters and can be swept; `backtest.json` runs them with
no overrides.

| Parameter | Value | Meaning |
|---|---:|---|
| `breakoutLookback` | 55 | bars in the Donchian-style high |
| `fastEma` / `slowEma` | 20 / 100 | trend filter |
| `volZMin` | 0.5 | minimum volume z-score (period 20) |
| `atrPeriod` | 14 | ATR for the stop and trail |
| `stopAtr` | 1.5 | stop distance in ATR |
| `riskPct` | 1 | % of balance risked per trade |
| `maxBalancePct` | 10 | notional ceiling, % of free balance |
| `scaleR` | 2 | R at which half is banked |
| `scaleFraction` | 50 | % of the position sold at the scale-out |
| `trailAfterR` | 2 | R at which the trail starts |
| `trailAtr` | 2 | trail distance behind the close, in ATR |
| `maxBars` | 360 | time stop, bars |

## Reproduce

Requires the .NET 10 SDK (`global.json`: 10.0.100, `latestFeature`).
From the repository root, with this directory at
`examples/community/alex1993azo-collab-free-roll-ratchet/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/alex1993azo-collab-free-roll-ratchet/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/alex1993azo-collab-free-roll-ratchet/backtest.json --output ./reports
```

`documents validate` prints `Free-roll ratchet breakout: valid (0 warnings)`.
The Engine writes `reports/free-roll-ratchet/result.json`; the `result.json`
here is that file, from a run at commit `0cc833d` (Engine 1.0.1). Rerunning the
commands above reproduces it field for field apart from the wall-clock fields
(`runStarted`, `runFinished`, `elapsedSeconds`).

## What the submitted run shows

From `result.json` (USDT currency, 2025-01-01 00:01 → 2025-01-04 11:20 UTC):

| Figure | Value |
|---|---:|
| Iterations / events | 5,000 bars / 506 events |
| Orders / fills | 43 / 128 (partial fills, 10% bar-volume participation) |
| Positions | 17 (16 closed, 1 open at the end of the data) |
| Winners / losers / win rate | 9 / 7 / 56.3% |
| Average winner / loser | +623.81 / −550.12 USDT |
| Total P&L (USDT) | **+1,733.31 USDT (+0.17%)** |
| Realized / unrealized | +1,663.24 / +70.08 USDT |
| Commissions | 3,307.26 USDT |
| Max drawdown | 1,778.70 USDT (0.18%) |
| Profit factor / expectancy | 1.46 / +110.21 USDT |
| Sharpe / Sortino | 3.48 / 7.76 |

Mechanics a reviewer can see in the same file: 9 of the 16 closed positions
reached +2R and produced a `Sell Market` reduce-only scale-out (about half the
position each; the protective stop was resized to the remainder on the next
bar); the other 7 left on the original stop; all 16 closed through the stop
order (`exitReason: stop`), which is either the initial 1.5 ATR stop or the
trailed one. The USDT ending balance (901,471.44) is lower than the start
only because the open position bought 1.742954 BTC (the BTC balance ends at
11.742954); account value in USDT is the starting balance plus `totalPnl`.

### Honest limits

- The series is a seeded random walk; the positive P&L is not evidence of an
  edge and is not claimed as one.
- On one-minute synthetic bars the 0.1% commission is a large share of a 1.5
  ATR stop: commissions (3,307 USDT) are about twice the net P&L. On a real
  venue the same document belongs on a higher timeframe or with maker entries
  (`orderType: limit`, `postOnly: true`) — both are parameters of `act.order`
  in the same document.
- The 10% notional cap makes the effective risk per trade smaller than the
  nominal 1% on this data (see Position sizing above).

## Files

| File | What it is |
|---|---|
| `strategy.json` | the strategy document (schema 2.0, 18 nodes) |
| `backtest.json` | the runnable backtest configuration |
| `result.json` | the Engine's JSON result of that configuration |
| `README.md` | this file |

Prepared with AI assistance (the document, config and text were drafted with
an AI coding assistant); every command above was run and the figures checked
against the resulting `result.json`.
