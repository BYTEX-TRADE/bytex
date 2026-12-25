# Volume-confirmed Donchian breakout — XIAOD

Community strategy track, Bytex DoraHacks hackathon. Author: XIAOD.
AI assistance was used to draft and test this entry; every number below is
from an actual run described in "Evidence", and its limits are stated there.

## Idea

A 55-bar Donchian breakout on 4h bars is the classic Turtle entry, but on
crypto most breakouts are fake: price pokes above the range, no money
follows, and it falls back in. This strategy refuses to buy a breakout
unless two independent witnesses agree:

- **Money flow (MFI 14 > 55)** — volume-weighted buying pressure is
  actually behind the move, not just a thin-book wick.
- **Trend strength (ADX 14 > 20)** — the market is trending, so a breakout
  has something to ride. In a range, the same signal is skipped.

Long-only spot, one position at a time (`onlyWhenFlat`).

## Rules

| Part | Rule |
|---|---|
| Market / timeframe | BTCUSDT spot, 4h bars (`bx-market:v2/BINANCE/BTCUSDT`) |
| Entry | Close crosses above Donchian(55) upper band with the current bar excluded, MFI(14) > 55, ADX(14) > 20, cooldown and daily-loss gates open |
| Sizing | `riskPercent` 0.5% of balance to the stop, capped at 25% of balance notional (`maxPercentOfBalance`). The stop price fed to sizing is `close − 2×ATR`, computed in-graph with `ind.math` |
| Stop | Entry − 2×ATR(14), placed by `risk.exit` |
| Target | 3R |
| Trail | Stop to breakeven after +1R |
| Time stop | 42 bars (≈7 days) |
| Cooldown | 6 bars after a losing close |
| Daily loss gate | No new entries after −2% realised on the UTC day |

Parameter rationale: 55 bars is the Turtle System-2 lookback (≈9 days of
4h bars) — slow enough that fees don't eat the edge; my 1h/20-bar variant
of this idea traded 58 times and lost 1.6% mostly to fees, which is why
the timeframe and lookback are what they are. 2×ATR keeps the stop outside
normal 4h noise; 3R with a breakeven trail matches a ~50% win rate.

## Evidence — engine run (2026-12-25)

Validated and backtested with the actual engine (commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405):
`documents validate` → valid, 0 warnings. Catalog: Bitget public BTCUSDT
1h candles (5,000 bars, 2026-05-30 → 2026-12-25 UTC) resampled to 4h
(1,232 bars), imported under the BINANCE instrument id the document
references (Binance REST is 451-restricted from the run location, so the
instrument definition was added manually with 0.10% maker/taker fees;
price data itself is Bitget's). `result.json` in this directory is the
engine's own output.

- Start 100,000 USDT → end **99,098.66 USDT (−0.90%)**
- 9 closed positions, 2 wins (22.2%), fees 386.84 USDT,
  max drawdown 2,731.14 USDT (2.72%), profit factor 0.76

The Python mirror below said +3.13% over 8 trades; the engine disagrees
(fill model and indicator seeding differ, and the engine took one more
trade). The engine number is the one to trust. On this window the
strategy loses money after fees — submitted as a risk-controlled
template, not as a profitable system.

## Mirror evidence (pre-engine, superseded)

The figures below are from an **equivalent Python mirror** of this exact
rule set, kept for comparison; the engine run above supersedes them. Mirror assumptions: signals on
bar close filled at next open, 0.10% fee and 2bp slippage per side,
stop checked before target inside a bar (pessimistic), ADX/MFI/ATR are
standard Wilder/typical-price implementations and may differ in the last
digits from the engine's.

- Data: Bitget public BTCUSDT 1h candles, 5,000 bars,
  2026-05-30 → 2026-12-25 UTC, resampled to 4h (1,250 bars).
  SHA-256 of the bar set: `8848673bd6e9f64f85028b94cd561e5d818b769786c077c3011ba8fac0ff11d8`
- Start 100,000 USDT → end **103,127.56 USDT (+3.13%)**
- 8 trades, 4 wins (50.0%), fees 346.32 USDT, max drawdown 1,199.02 USDT (1.16%)

8 trades is a small sample. This is a risk-controlled breakout template
with sane defaults, not a proven money printer.

## Reproduce

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/xiaod-volume-momentum-breakout/strategy.json

# 2. Prepare a catalog with BTCUSDT 4h bars, e.g. from a CSV export:
bytex catalog import-csv --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --columns timestamp,open,high,low,close,volume

# 3. Run the backtest; submit reports/<run-id>/result.json as result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/xiaod-volume-momentum-breakout/backtest.json \
  --output ./reports
```

`backtest.json` in this directory is the runnable config (100,000 USDT
starting balance, no parameter overrides — document defaults are the
submitted parameters).
