# Ichimoku cloud breakout

A long-only BTCUSDT strategy for 4-hour bars, using the canonical Ichimoku settings (conversion 9, base 26, span B 52). The idea is that the Ichimoku cloud — the zone between the two displaced span lines, built from past range midpoints — acts as a support/resistance region, and a close through the top of that zone, with short-term momentum already aligned, marks a trend resuming upward rather than a single-bar price spike:

- **Cloud breakout:** the close crosses above the top of the cloud (`cloudTop`) on a completed bar.
- **Momentum alignment:** the conversion line (9-bar midpoint) is above the base line (26-bar midpoint).
- **Trend guard:** the close is above its 50-bar SMA. The SMA is only a regime filter; there is no moving-average crossover trigger.

This is a third, materially different Community strategy from my Aroon/regression entry in PR #2998 and my OBV volume-pressure entry in PR #3061. The entry is defined by the displaced midpoint cloud, not by Aroon freshness, regression fit, signed volume, an EMA cross, RSI mean reversion, a Donchian range breakout, Keltner/ROC, Supertrend/ADX or a price z-score snap-back. The Ichimoku periods are the conventional 9/26/52 values, not values fitted to this dataset.

## Rules

Market: Binance BTCUSDT spot, 4-hour `last` bars, long only, one position at a time.

Entry, evaluated on completed bars:

1. Close crosses above the Ichimoku cloud top.
2. Conversion line is above the base line.
3. Close is above the 50-bar SMA.
4. The 6-bar post-loss cooldown is clear.

Position sizing and exits:

- Risk sizing targets `0.5%` of the balance at the 2×ATR(14) stop, capped at `20%` of the free balance in notional.
- Protective stop: `2 × ATR(14)` below the fill.
- Target: `2.5R`.
- The stop moves to breakeven after `1R`.
- Time stop: 90 bars (15 days).
- After a losing position closes, no new entry for 6 bars (1 day).

## Data and assumptions

The submitted result uses public Binance monthly spot klines for BTCUSDT 4h from January 2023 through November 2026: 8,580 bars, from `2023-01-01T00:00:00Z` through the bar starting `2026-11-30T20:00:00Z`. This is the same verified public dataset used for my first two Community strategies.

The archives are not redistributed in this directory. `fetch-data.py` downloads them from Binance's public data archive and builds the CSV; `data-checksums.txt` records the SHA-256 of each of the 47 monthly ZIP files used for `result.json`.

The instrument definition in `instrument.json` uses a `0.01` USDT price increment, a `0.00001` BTC size increment, and `0.1%` maker and taker fees. The backtest starts with `100,000 USDT` in a cash account and no BTC. There is no parameter override in `backtest.json`; the defaults in `strategy.json` are the tested defaults.

## Reproduce

Run from the repository root with the .NET 10 SDK:

```bash
python3 examples/community/hoanganhdepzai1566-jpg-ichimoku-cloud-breakout/fetch-data.py
(cd data/raw && sha256sum -c ../../examples/community/hoanganhdepzai1566-jpg-ichimoku-cloud-breakout/data-checksums.txt)
```

Then build the catalog, validate the document against it, and run the backtest:

```bash
dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/hoanganhdepzai1566-jpg-ichimoku-cloud-breakout/instrument.json

dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file data/btcusdt-4h-2023-2026-11.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/hoanganhdepzai1566-jpg-ichimoku-cloud-breakout/strategy.json \
  --catalog ./catalog

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/hoanganhdepzai1566-jpg-ichimoku-cloud-breakout/backtest.json \
  --output ./reports
```

Expected validation output:

```text
Ichimoku cloud breakout: valid (0 warnings)
```

The Engine writes `reports/ichimoku-cloud-breakout/result.json`. The `result.json` in this directory is that Engine output from commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK `10.0.405`, Linux x86_64. A second run reproduced the same orders, positions, ending balance, fees and drawdown; only elapsed-time fields differed.

## Result

Figures a reviewer can check in `result.json` (all money values are USDT):

| Figure | Value |
| --- | ---: |
| Orders | 244 |
| Positions | 81 closed, 0 open |
| Fills | 162 |
| Winners / losers | 22 / 59 |
| Win rate | 27.2% |
| Starting balance | 100,000.00 |
| Ending balance | 101,237.44832696 |
| PnL | +1,237.44832696 (+1.24%) |
| Fees | 2,981.26358934 |
| Maximum drawdown | 8,073.7216959 (7.47%) |
| Profit factor | 1.06 |
| Sharpe | 0.10 |

This result is weak and I am not presenting it as strong: maximum drawdown is about 6.5× total PnL, fees are about 2.4× PnL, the win rate is low, and 81 trades in one market, one timeframe and one mostly rising BTC regime is still a thin sample for a trend rule. It is not a claim of live profitability. The entry is submitted as an original, reproducible cloud-breakout document with its evidence stated plainly, including where that evidence is poor.

## Parameter neighbourhood

One parameter was changed at a time from the defaults (conversion 9, base 26, span B 52, SMA 50, target 2.5R), with the same data, fees and starting balance, using Engine parameter overrides:

| Variant | Positions | PnL (USDT) | Profit factor | Max drawdown (USDT) |
| --- | ---: | ---: | ---: | ---: |
| Defaults | 81 | +1,237.45 | 1.06 | 8,073.72 |
| Conversion 7 | 87 | +1,659.84 | 1.07 | 7,252.32 |
| Conversion 11 | 77 | +3,619.93 | 1.17 | 5,785.56 |
| Base 22 | 87 | -1,607.23 | 0.93 | 7,385.83 |
| Base 30 | 77 | +1,082.57 | 1.05 | 4,941.15 |
| Span B 44 | 79 | -566.11 | 0.97 | 10,268.54 |
| Span B 60 | 79 | +1,236.06 | 1.06 | 8,787.68 |
| SMA 40 | 83 | +252.60 | 1.01 | 8,474.05 |
| SMA 60 | 80 | +223.81 | 1.01 | 9,075.47 |
| Target 2R | 81 | +1,350.98 | 1.06 | 6,891.44 |
| Target 3R | 81 | +1,262.12 | 1.06 | 7,716.85 |

Eight of ten neighbours stay positive, but two (base 22 and span B 44) turn negative and every variant's maximum drawdown is several times its PnL, so the result is fragile rather than robust. The defaults are the canonical Ichimoku values, not the best neighbour shown.

## AI disclosure

AI assistance was used to design the strategy document, write this README and the data-fetch script, and run the validation and backtests. The reported figures are real Engine output from the commands above, checked across two runs. No exchange account, API key or live order was used.
