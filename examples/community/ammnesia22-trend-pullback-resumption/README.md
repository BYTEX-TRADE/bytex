# Trend Pullback Resumption

Author: [@ammnesia22](https://github.com/ammnesia22)

A long-only 4h strategy document. It waits for a pullback inside an
existing uptrend to resume instead of buying the first dip or chasing
a fresh breakout.

## Rules

- **Watching:** price closes above EMA100 and RSI14 dips below 50 -
  the pullback is armed.
- **Entry:** RSI14 reclaims 50 while price still holds above EMA100;
  buy at market, sized to risk 0.5% of the balance to the EMA100 level
  and capped at 25% of the balance.
- **Protection:** stop 3.0 x ATR14 below entry, trailing 3.0 x ATR14
  behind the close.
- **Exit:** close back below EMA100 (trend break), or the trailing stop.
- **Instrument:** BTCUSDT (SIM market in the document), 4h bars.

## Why this shape

The bundled examples cover a plain EMA cross and a support bounce.
This document combines a slower trend filter with a momentum reclaim
so entries only happen when both direction and timing agree, and it
uses the phase machine (watching -> armed -> manage) so a reclaim is
only traded after a real pullback, not on every RSI cross.

## Backtest

`backtest.json` in this folder is the engine backtest configuration
and `result.json` is the unedited engine output for it. The catalog is
the bundled deterministic sample catalog (synthetic random-walk bars,
seed 42), written with 90,000 one-minute bars so the 4h aggregation
has about 375 bars - enough for the EMA100 warm-up. This proves the
document runs end to end in the engine; it is not market performance.

An independent Python sanity backtest on public Binance BTCUSDT 4h
data (warm-up from 2023-11-01, trading 2024-01-01 to 2026-12-15 UTC,
0.10% fees and 0.05% slippage per side, signals on bar close filled at
next bar open), with a disclosed parameter sweep, lives at
https://github.com/ammnesia22/bytex-hackathon-prep/tree/main/backtest

| Metric (Python sanity check) | Value |
| --- | ---: |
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

The Python numbers will differ from the engine result: sizing and
trailing-stop details are not identical, and the engine run above
uses synthetic sample data.

## Reproduce it yourself

From the repository root:

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ammnesia22-trend-pullback-resumption/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-ammnesia22 90000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ammnesia22-trend-pullback-resumption/backtest.json --output ./reports
```

## Risk note

Example strategy for education and engine testing, not financial
advice. Past backtest results do not predict future returns.
