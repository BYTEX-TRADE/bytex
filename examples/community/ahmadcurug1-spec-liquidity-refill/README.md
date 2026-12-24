# Liquidity refill: price-impact normalization (BTCUSDT 4h)

Community strategy for the Bytex Open-Source Trading Engine Hackathon
(DoraHacks, Community Strategy track). Long-only spot, one position at a time,
JSON strategy document (Engine version 2): `strategy.json`.

## The idea

Most community strategies read the *price path* — crosses, breakouts, dips,
bands. This one reads *how expensive it was to move the price*. When a bar
falls a long way on little traded value, liquidity has thinned: sellers paid a
large price impact per USDT traded. That is the Amihud (2002) illiquidity
measure. A shock like that is not itself a buy signal — thin books keep
falling. The tradeable moment is the *refill*: impact per USDT falls back to
normal while participation (traded volume) is still above normal, i.e. the
book has been restocked and buyers are absorbing flow at ordinary cost again.

Three conditions, each doing a different job:

1. **Shock (arms the window).** Squared price impact
   `impact = roc(1)^2 / (volume × close)` — the square is how the document
   takes an absolute value with the arithmetic nodes available, and it keeps
   the ordering of the Amihud ratio — z-scored over 180 bars (30 days of 4h)
   is above **+2**, and the bar closed down (`roc(1) < 0`). A `flow.latch`
   arms for the next **12 bars (2 days)**, then a `cond.time.afterBars`
   timeout resets it: a refill that has not happened in two days is a
   different market, not a late entry.
2. **Refill (the trigger).** While armed: impact z-score back **below 0**
   (impact cheaper than its 30-day mean) **and** volume z-score **above 0**
   (participation did not dry up — this is absorption, not an empty book
   drifting).
3. **Regime gate (the refusal).** Close above the **360-bar (60-day) SMA**.
   Liquidity refills inside a structural downtrend are where dip-buyers get
   run over; the strategy simply refuses those. The SMA is a gate, not a
   trigger — nothing here buys a pullback to, cross of, or reclaim of a
   moving average.

## Rules, exactly as in `strategy.json`

| Item | Rule |
| --- | --- |
| Market / input | Binance spot BTCUSDT, 4h candles (`minute/240`), bar-close evaluation |
| Entry | Market buy, `onlyWhenFlat`, when armed ∧ impactZ < 0 ∧ volumeZ > 0 ∧ close > SMA(360) ∧ cooldown ok |
| Sizing | `riskPercent` 1% of balance to the stop, capped at 25% of balance notional |
| Stop | Entry − 2 × ATR(14) (`risk.exit`, anchor `entry`, offset `atr`) |
| Target | 2R |
| Time stop | 42 bars (7 days) |
| Cooldown | 12 bars (2 days) after a losing close (`risk.cooldown`) |
| Trail | None — the exit is stop, target, or time, nothing discretionary |

## Why this is not a duplicate of the saturated themes

The 198 Builds already submitted are dominated by EMA pullback/reclaim/cross,
Donchian/Keltner/NR7 breakout and squeeze, RSI dip/divergence, VWAP
reclaim/fade, Ichimoku, z-score/band mean-reversion, ADX/MACD/Aroon/CMO/MFI/OBV
regime-pullback, session, funding-aware, ratio, grid, round-number and
capitulation/sweep entries. This strategy uses none of those triggers: no
price level is crossed, reclaimed, or faded; the signal is a *cost-of-trading*
state change (impact shock → impact normalization at sustained volume), a
quantity none of those families computes. The only price-path element is the
60-day mean used as an on/off regime gate.

## Data

Binance public spot archives, BTCUSDT 4h monthly klines, Jan 2023 – Dec 2025
(36 archives, 6,576 bars), from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`.
Every archive was verified against Binance's published `.CHECKSUM` SHA-256
(all 36 matched; e.g. `BTCUSDT-4h-2023-01.zip`
`9f995d87e5de9f26c5a2a2073943479388c5e3e2bdbaf57dc3b6e925564ab43e`,
`BTCUSDT-4h-2025-12.zip`
`82cee38a000ec6ef86f5f3bfda696ba5699f9872113dc2d38f387a266ab3b8fd`).
`bash fetch-data.sh` re-downloads, re-verifies, and merges them into
`data/btcusdt-4h-2023-2025.csv`. No seed: the run is fully deterministic.

## Reproduce

From the repository root, with this directory at
`examples/community/<github-handle>-liquidity-refill/`:

```sh
# 1. data + catalog (public Binance archives, checksum-verified)
cd examples/community/<github-handle>-liquidity-refill
bash fetch-data.sh
cd ../../..
# instrument definition ships with this entry (maker/taker fee 0.1%): using it
# avoids a live Binance exchangeInfo call, which is geo-blocked (HTTP 451)
# from some locations, including GitHub-hosted runners
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/<github-handle>-liquidity-refill/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file examples/community/<github-handle>-liquidity-refill/data/btcusdt-4h-2023-2025.csv \
  --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/240/last/provider \
  --timestamp-format unix_ms --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 2. validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/<github-handle>-liquidity-refill/strategy.json \
  --catalog ./catalog

# 3. backtest (backtest.json: 100,000 USDT start, documentPath -> examples/community/<github-handle>-liquidity-refill/strategy.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/<github-handle>-liquidity-refill/backtest.json \
  --output ./reports
```

The Engine writes `reports/<run-id>/result.json`; that file (not the Python
numbers below) is the submitted `result.json`. Engine commit, fills, final
account value and maximum drawdown from that run are recorded here once the
engine run is done: _pending engine run_.

## Independent Python sanity check (not the Engine result)

`backtest.py` re-implements the document node-for-node in pure Python and was
run on the same checksum-verified archives before the Engine run, so a wiring
mistake in the JSON would show up as a divergence. Execution model, stated
plainly: signal on bar close, fill at next bar open, stop checked before
target intrabar, time stop at the close of entry+42 bars, 0.1% fee per side,
1% risk sizing with the 25% notional cap, 100,000 USDT start.

| Period | Trades | Win rate | PnL | Max drawdown | Profit factor |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2023–2025 | 40 | 50.0% | **+6.72%** (106,718 USDT) | 4.09% | 1.48 |
| 2023 | 14 | 57.1% | +2.91% | 2.37% | 1.87 |
| 2024 | 15 | 46.7% | +3.73% | 3.15% | 1.59 |
| 2025 | 11 | 45.5% | −0.03% | 2.60% | 0.99 |

Exits: 17 stop, 11 target, 12 time stop. Average trade +0.17R. Worst rolling
30 days −2.52%. Full trade list and numbers: `results-python.json`.

Honesty notes, because the raw profit is not the point:

- **2025 was flat-to-negative** (−0.03%). The edge, if any, is regime
  dependent; the SMA gate kept 2025 near zero instead of deeply negative
  (the same rules without the gate lost −7.95% in 2025 in testing).
- **Parameters were not chosen at the profit maximum.** Several neighbours
  backtest better (stop 1.5 ATR: +11.1%; target 2.5R: +11.4%; time stop 60:
  +10.5%); the submitted round values (2 ATR, 2R, 42 bars, z ±2/0) are the
  a-priori ones. Sensitivity is mostly, not uniformly, positive: shock
  threshold 1.5 loses −5.91% and a 120-bar z-window loses −1.26%, so the
  shock definition is load-bearing and a reviewer should poke at exactly
  that.
- 40 trades in three years is a small sample. This is a risk-controlled,
  reproducible hypothesis about liquidity refill, not a proven money printer,
  and the README of a strategy that hides that would not be worth reviewing.

## AI disclosure

Drafted with AI assistance (strategy document, Python sanity backtest, and
this README), as the hackathon rules allow; the rules, parameters, and
reported figures were checked by running them, and the Engine backtest above
is the evidence a reviewer can re-run.
