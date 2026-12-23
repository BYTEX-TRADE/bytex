# Aroon thrust with OBV slope confirmation

A long-only trend entry that asks volume to confirm the trend before it pays for
it. Aroon says *when* the trend is intact; the slope of on-balance volume says
whether the move is being paid for. A trend that Aroon sees but volume does not
is skipped.

## The idea

Aroon Up measures how recently the instrument made a high over the lookback
window; Aroon Down measures how recently it made a low. Both high reads a market
that keeps printing new highs, both low a market that keeps printing new lows,
and the two crossing each other is the classic trend-change tell.

Aroon alone is happy on a quiet drift with no participation behind it. On-balance
volume accumulates the day's volume with the sign of the close-to-close change, so
its slope over a short lookback is a cheap read on whether buyers are actually
showing up. Requiring a positive OBV slope over ten bars filters out the trends
that exist only in price.

**Entry** (all three must hold on a bar close):

- Aroon Up ≥ 85 — a high was made within the top 15% of the lookback window.
- Aroon Down ≤ 15 — no low in the bottom 15% of the window.
- OBV slope over 10 bars > 0 — volume is accumulating, not distributing.

**Exit** is left to `risk.exit`: a stop two ATR below the fill, a target at 2R,
and a trail to breakeven once the trade is 1R in profit. No discretionary exit
condition is wired, so a position leaves on the stop, the target or the trail.

**Sizing** is a fixed 0.5 BTC per entry, with `onlyWhenFlat` so the entry cannot
pyramid.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT` (the engine's simulated BTC/USDT spot
  instrument, price precision 2, size precision 6).
- Candle series: 1-minute bars, `last` price, from the provider.
- Data: the engine's deterministic synthetic random walk from
  `examples/Bytex.Examples -- write-sample-catalog`, seed 7, 5,000 bars starting
  at 50,000 USDT from 2025-01-01T00:00:00Z. Regenerate it with the command in
  "Reproduce the run" — no subscription or download is involved, so a reviewer
  gets byte-identical input.

## Reproduce the run

From the repository root, on commit `a0e400c` (`Hackathon (#2)`) with .NET SDK
10.0.405:

```bash
# 1. the synthetic catalog this run reads
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000

# 2. validate the document
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/rizkijack-aroon-obv-thrust/strategy.json

# 3. the backtest
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/rizkijack-aroon-obv-thrust/backtest.json
```

The run writes `result.json` and a tearsheet into
`reports/aroon-obv-thrust/aroon-obv-thrust/`.

## Figures a reviewer can check

`result.json` in this directory is that run's output, unedited. Currency is USDT.

| Figure | Value |
| --- | --- |
| Bars processed | 5,000 (2025-01-01T00:01Z → 2025-01-04T11:20Z) |
| Orders | 93 |
| Positions | 31, all closed |
| Win rate | 51.6% (16 winners, 15 losers) |
| Average hold | 2h 03m 42s |
| Starting balance | 1,000,000.00 USDT |
| Ending balance | 1,000,325.20 USDT |
| Total P&L | +325.20 USDT (+0.03%) |
| Commissions | 1,669.27 USDT |
| Max drawdown | 622.91 USDT (0.06%) |
| Sharpe / Sortino | 2.65 / 8.01 |
| Profit factor | 1.28 |
| Expectancy | 10.49 USDT per trade |

## What the run does not show

The input is a synthetic random walk, so the figures say the graph wires up and
trades the way it is meant to — they say nothing about the edge on a real market.
Run the same document against an archived catalog before drawing conclusions from
it. The fees matter at this frequency: 31 round trips cost 1,669 USDT against a
325 USDT gross edge, which is why the entry asks Aroon for 85/15 rather than the
default 70/30 — the looser gate traded 77 times and lost money to commissions.
