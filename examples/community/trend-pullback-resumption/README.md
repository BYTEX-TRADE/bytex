# Trend Pullback Resumption

Author: [@ammnesia22](https://github.com/ammnesia22)

A long-only 4h strategy document. It waits for a pullback inside an
existing uptrend to resume instead of buying the first dip or chasing
a fresh breakout.

## Rules

- **Trend filter:** close above EMA100.
- **Entry:** RSI14 crosses up through 50 while the trend filter holds
  (momentum reclaiming its midpoint after a pullback), filled at market.
- **Exit:** close below EMA100 (trend break), or a 3.0 x ATR14 trailing stop.
- **Sizing:** risk 0.5% of equity per trade, position capped at 25% of
  equity, no leverage, no shorting.
- **Instrument in the document:** BTCUSDT on Binance, 4h bars.

## Why this shape

The bundled examples cover a plain EMA cross, RSI mean reversion and a
support bounce. This document combines a slower trend filter with a
momentum reclaim so entries only happen when both direction and timing
agree, and it sizes from ATR so the same document behaves consistently
when volatility changes.

## Backtest

Independent Python sanity backtest on public Binance BTCUSDT 4h data
(warm-up from 2023-11-01, trading 2024-01-01 to 2026-12-15 UTC,
0.10% fees and 0.05% slippage per side, signals on bar close filled at
next bar open), with a disclosed parameter sweep:
https://github.com/ammnesia22/bytex-hackathon-prep/tree/main/backtest

| Metric | Value |
| --- | --- |
| Starting balance | 10000.00 USDT |
| Final equity | 10766.42 USDT |
| Total return | 7.66% |
| Buy and hold return | 4.67% |
| Trades | 86 |
| Win rate | 30.23% |
| Profit factor | 1.442 |
| Max drawdown | 6.41% |
| Sharpe (annualized) | 0.782 |
| Exposure | 28.29% of bars |

That Python result is not a Bytex engine result. Before this is opened
as an upstream PR, the document still has to be validated and
backtested in Bytex itself:

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/trend-pullback-resumption/trend-pullback-resumption.json
```

## Risk note

Example strategy for education and engine testing, not financial
advice. Past backtest results do not predict future returns.
