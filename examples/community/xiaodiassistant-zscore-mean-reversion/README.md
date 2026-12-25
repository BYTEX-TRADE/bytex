# Z-score mean reversion in a range regime — XIAOD

Community strategy track, Bytex DoraHacks hackathon. Author: XIAOD.
AI assistance was used to draft and test this entry; every number below is
from an actual run described in "Evidence", and its limits are stated there.

## Idea

Buying oversold dips works until the one time the dip is the start of a
crash. This strategy only buys a dip when three guards agree it is a dip
and not a cliff:

- **Statistically stretched** — z-score of the close over 20 bars below
  −1.5 *and* RSI(14) below 40. Either alone fires too often.
- **Not trending** — ADX(14) below 25. Mean reversion is a range-regime
  trade; in a strong downtrend the "oversold" reading just stays oversold.
- **Longer trend intact** — close still above the 100-bar EMA, so we are
  buying a pullback inside an uptrend, not averaging into a bear market.

Exit is the mean itself (Bollinger middle band), which is the whole point
of the trade; there is no trailing stop because holding past the mean
turns a reversion trade into a trend trade it never signed up for.
Long-only spot, one position at a time (`onlyWhenFlat`).

## Rules

| Part | Rule |
|---|---|
| Market / timeframe | BTCUSDT spot, 1h bars (`bx-market:v2/BINANCE/BTCUSDT`) |
| Entry | z-score(20) < −1.5, RSI(14) < 40, ADX(14) < 25, close > EMA(100), cooldown and daily-loss gates open |
| Sizing | `riskPercent` 0.5% of balance to the stop, capped at 25% of balance notional. Stop price fed to sizing is `close − 1.2×ATR`, computed in-graph with `ind.math` |
| Stop | Entry − 1.2×ATR(14), placed by `risk.exit` |
| Target | Bollinger(20, 2) middle band (`target.unit = level`) |
| Time stop | 48 bars (2 days) — if it has not reverted by then, the thesis is wrong |
| Cooldown | 12 bars after a losing close (the entry condition is level-based, so without this it would re-buy the same dip immediately after a stop-out) |
| Daily loss gate | No new entries after −2% realised on the UTC day |

Parameter rationale: −1.5σ is roughly the 7th percentile of a normal
distribution — stretched enough to matter, frequent enough to trade;
stricter −1.8/RSI 35 fired only twice in seven months. 1.2×ATR is a tight
stop because a reversion trade that keeps falling has invalidated itself;
the position is sized to that stop, so the tight stop does not mean small
risk, it means fast invalidation.

## Evidence — engine run (2026-12-25)

Validated and backtested with the actual engine (commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405):
`documents validate` → valid, 0 warnings. Catalog: Bitget public BTCUSDT
1h candles (5,000 bars, 2026-05-30 → 2026-12-25 UTC) imported under the
BINANCE instrument id the document references (Binance REST is
451-restricted from the run location, so the instrument definition was
added manually with 0.10% maker/taker fees; price data itself is
Bitget's). `result.json` in this directory is the engine's own output.

- Start 100,000 USDT → end **98,752.04 USDT (−1.25%)**
- 12 closed positions, 4 wins (33.3%), fees 597.21 USDT,
  max drawdown 1,247.96 USDT (1.25%), profit factor 0.19

The Python mirror below said +0.66% with a 76.9% win rate; the engine
disagrees sharply (fill model, target handling and indicator seeding
differ). The engine number is the one to trust: on this window the
strategy loses money after fees. The entry's value is the regime gating
(ADX + EMA guards), not demonstrated profit.

## Mirror evidence (pre-engine, superseded)

The figures below are from an **equivalent Python mirror** of this exact
rule set, kept for comparison; the engine run above supersedes them. Mirror assumptions: signals on
bar close filled at next open, 0.10% fee and 2bp slippage per side,
stop checked before target inside a bar (pessimistic), target approximated
by SMA(20) at entry; RSI/ADX/ATR are standard implementations and may
differ in the last digits from the engine's.

- Data: Bitget public BTCUSDT 1h candles, 5,000 bars,
  2026-05-30 → 2026-12-25 UTC.
  SHA-256 of the bar set: `8848673bd6e9f64f85028b94cd561e5d818b769786c077c3011ba8fac0ff11d8`
- Start 100,000 USDT → end **100,664.14 USDT (+0.66%)**
- 13 trades, 10 wins (76.9%), fees 652.82 USDT, max drawdown 422.94 USDT (0.42%)

Honest read: high win rate, small wins, fees are the main opponent. The
value of the entry is the regime gating (ADX + EMA guards), not raw profit.

## Reproduce

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/xiaod-zscore-mean-reversion/strategy.json

# 2. Prepare a catalog with BTCUSDT 1h bars, e.g. from a CSV export:
bytex catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms --columns timestamp,open,high,low,close,volume

# 3. Run the backtest; submit reports/<run-id>/result.json as result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/xiaod-zscore-mean-reversion/backtest.json \
  --output ./reports
```

`backtest.json` in this directory is the runnable config (100,000 USDT
starting balance, no parameter overrides — document defaults are the
submitted parameters).
