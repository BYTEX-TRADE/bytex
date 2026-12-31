# Turn of the month, tested against every other part of the month

A long-only BTC/USDT spot strategy that holds for four days around each month end, plus a placebo test that runs
the same rules on 27 other windows of the month.

**Result: no edge.** The strategy lost 5.08% over 2018–2026 and ranked 16th of the 28 windows. The rules were fixed
before the first backtest and were not changed afterwards. It is published as a reproducible negative result and as
a template for testing calendar ideas, not as something to trade.

## Idea

Stock-market research describes a "turn of the month" effect: returns concentrated in the last trading day of a
month and the first three of the next. Bitcoin trades every day, so the same window here is the last calendar day
plus the first three. A calendar rule is easy to fool yourself with, because some part of the month always looks
best afterwards. `windowShiftDays` therefore moves the window without touching any other rule, and `placebo.json`
runs shifts 0 to 27.

## Rules

| | |
| --- | --- |
| Market | BTC/USDT spot, long only, no leverage |
| Input | 4-hour candles, stamped at their close, UTC |
| Entry | Market buy at 00:00 on the last calendar day of the month, up to 8 hours late if a candle is missing |
| Exit | Market sell at 00:00 on day 4 of the next month, or the stop |
| Volatility filter | No entry when the 14-day ATR is above 1.5 times the 90-day ATR |
| Stop | 5 × 14-day ATR below each fill, placed as soon as that fill arrives |
| Size | 1% of the free USDT balance at risk between entry and stop, capped at 40% of the balance |
| Limits | One entry per window, never re-entered after a stop or a skip. Order policy: 50% maximum exposure, one open position |

The ATR is the Engine's own, over 84 and 540 four-hour bars. The last window handled is saved with the strategy's
state, so a restart does not buy the same month twice. A gap through the stop can lose more than 1%.

## Reproduce

Engine 1.0.1, commit `0cc833d`. Run from the repository root. Python 3.9+ is needed for the data script only.

```sh
mkdir -p data/turn-of-month
python examples/community/n-g-amar-turn-of-month/prepare_data.py data/turn-of-month/btcusdt-4h.csv

dotnet build
dotnet build examples/community/n-g-amar-turn-of-month

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path data/turn-of-month/catalog --file examples/community/n-g-amar-turn-of-month/btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path data/turn-of-month/catalog --file data/turn-of-month/btcusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- --plugins examples/community/n-g-amar-turn-of-month/bin/Debug/net10.0 --log-level Warning backtest --config examples/community/n-g-amar-turn-of-month/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins examples/community/n-g-amar-turn-of-month/bin/Debug/net10.0 --log-level Warning backtest --config examples/community/n-g-amar-turn-of-month/placebo.json --output ./reports/placebo
```

**Data:** Binance's public monthly archives (`data.binance.vision`, spot, BTCUSDT, 4h), January 2018 to November
2026, no account needed. The script checks every archive against Binance's published checksum and the finished CSV
against SHA-256 `755f5858e8cb9c54cf5b30df751aaa3f6255b7611d9c02395da27624e868e7f0`. It holds 19,520 candles; 16 are
missing at the source.

**Assumptions:** 10,000 USDT start, 0.1% fee per fill, `ohlcPath` bars. Market orders decided on a candle close use
the Engine's candle estimate, which fills halfway from the close to that candle's high (buy) or low (sell). That is
a cautious cost for liquid BTC/USDT. No random seed affects the result.

## Figures to check

| `result.json`, USDT | |
| --- | --- |
| Final balance | 9,491.99 (−508.01, −5.08%) |
| Maximum drawdown | 1,309.55 (12.31%) |
| Fees | 259.06 |
| Orders / positions | 278 / 97 |
| Win rate | 44.3% |
| Profit factor / Sharpe | 0.80 / −0.19 |

A second run gave the same `result.json` except for `runStarted`, `runFinished` and `elapsedSeconds`. A separate
Python reimplementation of the rules, outside the Engine, reached −508.1 USDT.

## What the placebo runs show

| Window | Return |
| --- | --- |
| Best (shift 26) | +4.92% |
| **Turn of the month (shift 0)** | **−5.08%, 16th of 28** |
| Worst (shift 22) | −15.21% |

- Only 6 of the 28 windows made money after costs.
- Before costs, the average BTC move per trade was +0.44% with a standard error of 0.54%, which cannot be told apart
  from zero.
- In the separate reimplementation, the same trades made about +501 USDT with no costs and +231 USDT with fees only.
  The candle fill estimate accounts for the rest of the loss.
- Shift 26 is not a discovery. The best of 28 overlapping windows is expected to look good by chance.

## Limits

One market, one venue, and only 97 trades. Neighbouring windows overlap, so the 28 runs are not independent. The
settings were chosen by judgement, not optimised, and other settings were not tried.

Written with AI assistance (Claude). Not investment advice.
