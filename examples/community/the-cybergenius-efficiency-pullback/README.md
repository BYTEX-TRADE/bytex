# Efficiency-Gated Trend Pullback

Long-only BTC/USDT spot strategy on 1h candles, as an Engine version 2
strategy document (`strategy.json`). Author: The-CyberGenius.

## The idea

Many trend-following losses come from trading chop, and most pullback
entries fail because the "trend" was never efficient to begin with. This
strategy separates the two questions:

1. **Is the trend efficient?** Price above a rising EMA(50) *and* ADX(14)
   at least 22. ADX measures how directly price has travelled, so this
   gate is designed to keep the strategy out of most sideways noise.
2. **Is this a pullback ending, not a chase?** RSI(14) must have dipped
   below 40 (latched) and then cross back up through 45. The latch resets
   once RSI exceeds 55, so a stale dip cannot arm an entry forever.

An ATR volatility band (ATR/close between 0.2% and 3%) skips both dead
markets and panic candles. Entries are market orders decided on the bar
close. One position at a time, no pyramiding, no leverage, no shorting.

## Entry (all must hold on the bar close)

- Close > EMA(50), and EMA(50) higher than 5 bars ago (slope > 0).
- ADX(14) ≥ 22.
- RSI(14) dipped below 40 since it last exceeded 55 (latch), and crosses
  up through 45 on this bar.
- 0.2% ≤ ATR(14)/close ≤ 3%.
- Not in the 24-bar cooldown after a losing close.

## Exit (whichever comes first)

- Stop: entry − 2×ATR(14), fixed at entry, never widened.
- Target: 1.5R (entry + 3×ATR(14)).
- Trend break: close below EMA(50) for 2 consecutive bars.
- Time stop: 72 bars (3 days) in the position.

## Position sizing and risk rules

- Risk 0.5% of balance per trade (`riskPercent` sizing against the
  2×ATR stop), with a hard ceiling of 25% of balance as position value
  (`maxPercentOfBalance`), so a tight stop cannot turn into an oversized position.
- One position at a time (`onlyWhenFlat`).
- 24-bar cooldown after a losing position closes.
- Parameters are conventional defaults, not curve-fit: EMA 50, ADX 22,
  RSI 40/45/55, ATR band 0.2–3%, stop 2×ATR, target 1.5R, time stop 72.

## Reproduce the run

Engine commit reviewed: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

Validate the document (same validator as CI):

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/the-cybergenius-efficiency-pullback/strategy.json
```

Dataset: Binance Vision public archive, BTCUSDT spot 1h klines,
2025-07 to 2026-11 (17 monthly files, 12,432 bars,
2025-07-01T00:00Z to 2026-11-30T23:00Z). Public, no subscription:

```sh
for m in 2025-07 2025-08 2025-09 2025-10 2025-11 2025-12 \
         2026-01 2026-02 2026-03 2026-04 2026-05 2026-06 \
         2026-07 2026-08 2026-09 2026-10 2026-11; do
  curl -LO https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$m.zip
done
```

SHA-256 of each file is recorded in `result.json` under
`dataset.files`. Import the bars into a catalog as
`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider` (see
`docs/concepts/data.md`, `bytex catalog import-csv`), then from the
repository root:

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/the-cybergenius-efficiency-pullback/backtest.json \
  --output ./reports
```

`backtest.json` states: 10,000 USDT starting balance, cash account,
`ohlcPath` bar execution, percent fee model at rate 0.001 (0.1% per
fill), no parameter overrides, no seed (nothing in the run is random).

### About the numbers in result.json — read this

The author machine had no .NET SDK, so the engine backtest itself has
not been run by the author yet. `result.json` therefore contains a
**Python mirror** of the same rules (`backtest.py`, included), run by
the author on the exact dataset above, and it says so in its `source`
field. It is not presented as an engine result. The mirror assumes
next-open fills, intrabar stop/target with stop-first on ties, 0.1% fee
and 0.05% slippage per fill — slightly more pessimistic than the engine
config. Since the BYTEX team builds and backtests every community
strategy itself, the engine figures from `backtest.json` are the ones
that count; expect small differences from the mirror.

Mirror check (any machine, no SDK):

```sh
python3 backtest.py <dir-with-the-17-zips> result.json
```

## Reported figures (Python mirror, USDT)

| Figure | Value |
| --- | --- |
| Starting balance | 10,000.00 USDT |
| Final value | 9,867.87 USDT |
| Net PnL | −132.13 USDT (−1.321%) |
| Fills / closed trades | 16 / 8 |
| Winning trades | 2 of 8 (25%) |
| Max drawdown | 163.18 USDT (1.628%) |
| Fees paid | 39.70 USDT |
| Buy-and-hold over same window | 5,551.72 USDT (−44.5%) |

Exits: 2 target, 3 stop, 3 trend-break. Full trade list with entry/exit
times and prices is in `result.json` under `summary.trades`.

## Honest limitations

- **It lost money in this window** (−1.32%). The window was mostly a
  BTC downtrend (buy-and-hold −44.5%), and a long-only strategy mostly
  sat out: 8 trades in 17 months. Capital preservation worked
  (max drawdown 1.63%); profit did not. No performance claim is made.
- The sample is tiny. 8 trades cannot prove or disprove an edge; the
  gates are deliberately strict, which is the trade-off being shown.
- In a vertical bull run it will underperform buy-and-hold badly:
  pullback-only entries plus a 1.5R cap leave most of the move behind.
- In range markets the ADX gate reduces, but does not eliminate,
  whipsaw losses; three of eight exits here were trend-breaks.
- Mirror-vs-engine fill differences (above) mean exact figures will
  move when the engine runs it.
- Past backtest is not future return. Hackathon submission, not
  financial advice; no real money was traded.

## AI disclosure

Yes — AI tools (Muse) helped design the strategy document, write the
Python mirror and this README. The author ran the mirror backtest
himself on the dataset above and checked the document with the
engine's own validator logic; every number reported here comes from
that run. No figures were invented.
