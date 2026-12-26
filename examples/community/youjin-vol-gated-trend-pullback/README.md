# Volatility-gated trend pullback

Long-only BTCUSDT strategy on 1-hour bars (60-minute candle series), submitted
as a version 2 strategy document (`strategy.json`). No C# required.

## Idea

Most trend-pullback entries fail for one of two reasons: the "trend" is
actually chop, or the entry is taken during a volatility spike where the stop
distance explodes and position sizing collapses. This strategy gates the
classic pullback-reclaim entry behind both checks:

1. **Trend regime** — close above EMA200.
2. **Trend strength** — ADX14 above 25 (Wilder's textbook "strong trend"
   threshold; below it, pullbacks are noise).
3. **Volatility gate** — z-score of ATR14 over the last 100 bars below 1.0.
   Entries are skipped while volatility is more than one standard deviation
   above its recent mean, i.e. during spike regimes where a 2xATR stop is
   either too wide to size or too tight to survive.
4. **Pullback** — RSI14 below 50 (bought weakness, not strength).
5. **Trigger** — close crosses back above EMA20 at bar close (reclaim).

## Risk rules

- Position size: risk 0.75% of equity to the stop (`riskPercent` sizing),
  notional capped at 25% of balance.
- Stop: 2xATR14 below entry. Target: 2.5R.
- Trail: stop moves to breakeven after +1R.
- Time stop: 72 bars (3 days) — a pullback that has not worked in 3 days is
  not the trade that was planned.
- One position at a time (`onlyWhenFlat`), repeat enabled.

Parameters are textbook values (EMA200/20, ADX 25, RSI 50, 2xATR, 2.5R), not
fitted to the backtest window. Sensitivity is reported below instead of
cherry-picking the best cell.

## Reproduce

Validate the document, then run the backtest configuration. The catalog must
contain BTCUSDT 60-minute bars on `SIM` covering the window you want to check
(see the data guide for importing candles).

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/youjin-vol-gated-trend-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/youjin-vol-gated-trend-pullback/backtest.json --output ./reports
```

The engine writes `reports/<run-id>/result.json`; that file is the
`result.json` to compare against.

## Reported figures (engine backtest)

Run on the BYTEX engine itself (commit 0cc833d, .NET SDK 10.0.405):
`documents validate` passes with 0 warnings (with and without `--catalog`),
and `backtest --config backtest.json` over public Binance BTCUSDT 1h klines
(2025-01-01 to 2026-12-26, 17,377 bars from `data-api.binance.vision`,
imported into a SIM catalog) produced `engine-result.json` /
`engine-summary.txt` in this directory:

| Metric | Engine value |
| --- | --- |
| Final equity | 99,264.43 USDT |
| Net return | -0.74% |
| Buy & hold same window | -44.99% |
| Positions | 14 (3 winners / 11 losers) |
| Win rate | 21.4% |
| Max drawdown | 1.61% |
| Sharpe | -0.28 |
| Profit factor | 0.70 |
| Fees paid | 700.09 USDT |

A stdlib Python mirror of the graph (`backtest_mirror.py`,
`mirror-result.json`) is kept as a cross-check; it trades more often
(53 trades, -5.33%) because its indicator seeding and fill model differ
from the engine's. The engine figures above are authoritative.

Mirror result, 100,000 USDT start (`mirror-result.json`):

| Metric | Value |
| --- | --- |
| Final equity | 94,666.70 USDT |
| Net return | -5.33% |
| Buy & hold same window | -44.99% |
| Trades | 53 |
| Win rate | 17.0% |
| Max drawdown | 6.79% |
| Sharpe (hourly, annualized) | -1.40 |
| Avg bars held | 11.2 |
| Exits | 44 stop / 9 target / 0 time |

Honest read: over a window where BTC fell ~45%, the engine run kept
drawdown to 1.6% and lost 0.74%, but the entry signal itself did not make
money — a 21.4% win rate does not clear the 28.6% breakeven a 2.5R target
needs, and fees (700 USDT) account for nearly all of the loss. The value
claimed here is the risk gating and reproducibility, not alpha.

Sensitivity (mirror, net return %): ADX gate 20 / 25 / 30 / 35 gave
-8.07 / -5.33 / -2.56 / -1.27 with 97 / 53 / 24 / 10 trades — stricter trend
gating monotonically improved results in this window, which is consistent
with the design intent but also exactly what overfitting would look like, so
the submitted default stays at the textbook 25. Stop 1.5–3xATR and target
1.2–2.5R were all negative; no parameter cell was positive.

## AI disclosure

Designed and written with AI assistance; the engine backtest and mirror
were run by the author and the figures above are their actual output.
