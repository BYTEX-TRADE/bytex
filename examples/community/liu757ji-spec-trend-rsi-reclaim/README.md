# Trend RSI reclaim

A long-only pullback strategy as a version 2 strategy document (`strategy.json`).
It buys weakness only inside an uptrend, and only after the weakness starts to
repair — not while RSI is still falling.

## Idea

- **Market / input:** `bx-market:v2/SIM/BTCUSDT`, 1-minute last-price bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated on bar close.
- **Trend filter:** close must be above the 100-bar simple moving average
  (`trendPeriod`). No entries against the trend.
- **Washout, then reclaim:** a latch arms when RSI(14) falls below 35
  (`oversold`). Entry requires RSI back above 38 (`reclaim`) while still below
  60 (`maxRsi`), so the strategy buys the repair, not the falling knife, and
  does not chase an already-hot move. The latch resets each time the entry
  phase is re-entered, so a stale washout from a previous trade cannot trigger
  the next one.
- **Order:** market buy, fixed 0.25 BTC (`size`), only when flat. One position
  at a time; entry nodes are phase-gated while a position is open.
- **Exit / risk (`risk.exit`):** stop 3 ATR(14) below entry (`stopAtr`),
  target at 2R (`targetR`), stop trailed to breakeven after +1R, and a
  240-bar time stop so a dead trade does not sit open.
- **Cooldown:** 30 bars (`cooldownBars`) with no new entry after a losing
  close.

All numbers above are document parameters and can be swept with
`parameterOverrides` in the backtest configuration. The defaults were
sanity-checked against the synthetic series below (an earlier tighter 1.5 ATR
stop was whipsawed by 1-minute noise and fees); they are a starting point, not
an optimised claim.

## Data

Synthetic, generated locally by the examples project — no external data, no
subscription, nothing to redistribute:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

That writes the SIM BTCUSDT instrument (maker/taker fee 0.1% each) and 5,000
deterministic random-walk 1-minute bars (`TestData.RandomWalkBars`, seed 7,
start price 50,000 USDT, 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z).
Starting balance 1,000,000 USDT, cash account, no starting BTC. Fills are the
simulated venue's, including partial fills against bar volume.

## Reproduce

From the repository root (engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.100):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/liu757ji-spec-trend-rsi-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/liu757ji-spec-trend-rsi-reclaim/backtest.json \
  --output ./reports
```

`backtest.json` points `payload.documentPath` at the submitted `strategy.json`
and reads `./catalog`; paths are relative to the repository root. The run
writes `reports/liu757ji-spec-trend-rsi-reclaim/result.json`; the submitted
`result.json` is that file. Rerunning reproduces the same fills and figures
(verified: two runs, identical fill list).

## Reported figures (check against `result.json`)

Currency USDT, 5,000 iterations:

| Figure | Value |
| --- | ---: |
| Orders | 77 |
| Fills | 54 |
| Positions (closed / open) | 25 (25 / 0) |
| Win rate | 44.0% (11 winners, 14 losers) |
| Starting balance | 1,000,000.00 USDT |
| Ending balance | 999,944.44 USDT |
| Realised P&L | -55.56 USDT (-0.01%) |
| Commissions | 662.89 USDT |
| Max drawdown | 419.14 USDT (0.04%) |
| Profit factor | 0.94 |
| Average position duration | 1h 22m 55s |

Honest read: on this synthetic series the strategy roughly breaks even before
the 0.1% taker fee and loses a little after it. The point of the submission is
a checkable, original document — trend filter, washout/reclaim latch, ATR
risk, cooldown — that a reviewer can validate, rerun and sweep, not a profit
claim on random-walk data.

## AI disclosure

Yes — an AI assistant helped design the node graph, write this README and run
the validation and backtests. Every figure above comes from actually running
the commands shown against the generated catalog; the document validates with
0 warnings.
