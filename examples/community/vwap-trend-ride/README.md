# VWAP trend ride — community strategy

A JSON strategy document for the Bytex engine. No C# required.

## Idea

Buy the first bar that closes **above** VWAP **only when ADX confirms a trend**
(ADX ≥ 25 by default). In a quiet market a VWAP cross is mostly noise; requiring
trend strength filters those out. Once in, the position is managed with:

- stop: 1.0 ATR below the previous bar's low;
- target: 2R from entry;
- trail: move to breakeven after 1R.

This is a trend-confirmation variant, not a parameter edit of the bundled
`ema-cross`, `breakout-retest` or `support-bounce` examples — it uses a different
indicator combination (`ind.vwap` + `ind.adx`) and a different entry rule.

## Market and timeframe

- Market: `bx-market:v2/SIM/BTCUSDT` (synthetic catalog included in the repo's
  quick-start setup).
- Timeframe: 1-minute bars, `last` price.

## Risk rules

| Rule | Value |
|---|---|
| Minimum ADX | 25 (adjustable 10–45) |
| Stop | previous bar low − 1.0 ATR (adjustable 0.1–3) |
| Target | 2R |
| Trail | breakeven after 1R |
| Sizing | fixed 0.25 BTC |
| Entry | only when flat, on bar close |

## Validation

```bash
bytex documents validate --document ./examples/community/vwap-trend-ride/strategy.json --catalog ./catalog
# VWAP trend ride: valid (0 warnings)
```

## Backtest

Config: `backtest-config.json` in this folder. Run with:

```bash
bytex backtest --config examples/community/vwap-trend-ride/backtest-config.json
```

Result on the sample 5,000-bar catalog (full console log in `backtest.log`):

```
Backtest vwap-trend-ride (BACKTESTER-001)
  Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-04T11:20:00.0000000Z
  Iterations:  5000 in 0.497s
  Orders:      30   Positions: 10 (closed 9, open 1)
  Win rate:    44.4 %   Winners: 4   Losers: 5   Avg duration: 00:39:40
  [USDT] start 1,000,000.00  end 985,631.93  pnl 12.96 (0.00%)  realized -24.19  unrealized 37.15  fees 251.26
           max drawdown 204.17 (0.02%)  sharpe 0.47  sortino 0.71  profit factor 0.96  expectancy -1.09
```

Honest note: the backtest is roughly flat (realized −24.19 USDT, one open
position with +37.15 unrealized). This entry is submitted as a strategy idea
with reproducible numbers, not as a claim of profitability.

## Files

- `strategy.json` — the strategy document (schemaVersion 2.0)
- `backtest-config.json` — runnable config pointing at `strategy.json`
- `backtest.log` — full console output from the run above
