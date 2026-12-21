# OBV pressure lead

A long-only BTCUSDT strategy for 4-hour bars. The idea is that signed volume can become unusually one-sided before price itself makes a new high:

- **Volume pressure:** the 120-bar z-score of on-balance volume (OBV) crosses above `+1`, so cumulative signed volume is more than one standard deviation above its own 120-bar mean.
- **Price has not already broken out:** the close must still be below the highest high of the prior 90 bars (current bar excluded). This is deliberately not a Donchian/range breakout entry.
- **Trend guard:** the close must be above its 50-bar SMA. The SMA is only a regime filter; there is no moving-average crossover trigger.

This is a second, materially different Community strategy from my Aroon/regression entry in PR #2998. It uses volume pressure leading price, rather than Aroon freshness or regression fit, and it is not an EMA cross, RSI mean reversion, Donchian breakout, Keltner/ROC, Supertrend/ADX or z-score price snap-back.

## Rules

Market: Binance BTCUSDT spot, 4-hour `last` bars, long only, one position at a time.

Entry, evaluated on completed bars:

1. The 120-bar z-score of OBV crosses above `+1`.
2. Close is above the 50-bar SMA.
3. Close is below the prior 90-bar high, excluding the current bar.
4. The 6-bar post-loss cooldown is clear.

Position sizing and exits:

- Risk sizing targets `0.5%` of the balance at the 2×ATR(14) stop, capped at `20%` of the free balance in notional.
- Protective stop: `2 × ATR(14)` below the fill.
- Target: `2.5R`.
- The stop moves to breakeven after `1R`.
- Time stop: 90 bars (15 days).
- After a losing position closes, no new entry for 6 bars (1 day).

## Data and assumptions

The submitted result uses public Binance monthly spot klines for BTCUSDT 4h from January 2023 through November 2026: 8,580 bars, from `2023-01-01T00:00:00Z` through the bar starting `2026-11-30T20:00:00Z`. This is the same verified public dataset used for my first Community strategy.

The archives are not redistributed in this directory. `fetch-data.py` downloads them from Binance's public data archive and builds the CSV; `data-checksums.txt` records the SHA-256 of each of the 47 monthly ZIP files used for `result.json`.

The instrument definition in `instrument.json` uses a `0.01` USDT price increment, a `0.00001` BTC size increment, and `0.1%` maker and taker fees. The backtest starts with `100,000 USDT` in a cash account and no BTC. There is no parameter override in `backtest.json`; the defaults in `strategy.json` are the tested defaults.

## Reproduce

Run from the repository root with the .NET 10 SDK:

```bash
python3 examples/community/hoanganhdepzai1566-jpg-obv-pressure-lead/fetch-data.py
(cd data/raw && sha256sum -c ../../examples/community/hoanganhdepzai1566-jpg-obv-pressure-lead/data-checksums.txt)
```

Then build the catalog, validate the document against it, and run the backtest:

```bash
dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/hoanganhdepzai1566-jpg-obv-pressure-lead/instrument.json

dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file data/btcusdt-4h-2023-2026-11.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/hoanganhdepzai1566-jpg-obv-pressure-lead/strategy.json \
  --catalog ./catalog

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/hoanganhdepzai1566-jpg-obv-pressure-lead/backtest.json \
  --output ./reports
```

Expected validation output:

```text
OBV pressure lead: valid (0 warnings)
```

The Engine writes `reports/obv-pressure-lead/result.json`. The `result.json` in this directory is that Engine output from commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK `10.0.405`, Linux x86_64. A second run reproduced the same orders, positions, ending balance, fees and drawdown; only elapsed-time fields differed.

## Result

Figures a reviewer can check in `result.json` (all money values are USDT):

| Figure | Value |
| --- | ---: |
| Orders | 224 |
| Positions | 74 closed, 0 open |
| Fills | 148 |
| Winners / losers | 23 / 51 |
| Win rate | 31.1% |
| Starting balance | 100,000.00 |
| Ending balance | 104,245.2950488 |
| PnL | +4,245.2950488 (+4.25%) |
| Fees | 2,739.2395166 |
| Maximum drawdown | 3,505.02429138 (3.45%) |
| Profit factor | 1.23 |
| Sharpe | 0.31 |

Seventy-four trades is a larger sample than my first entry, but it is still one market, one timeframe and one mostly rising BTC regime. The win rate is low, fees consume a large share of gross movement, and maximum drawdown is close to total PnL. This is not a claim of live profitability.

## Parameter neighbourhood

One parameter was changed at a time from the defaults (OBV period 120, threshold +1, SMA 50, target 2.5R), with the same data, fees and starting balance, using Engine parameter overrides:

| Variant | Positions | PnL (USDT) | Profit factor | Max drawdown (USDT) |
| --- | ---: | ---: | ---: | ---: |
| Defaults | 74 | +4,245.30 | 1.23 | 3,505.02 |
| OBV period 105 | 86 | +4,523.64 | 1.20 | 4,970.40 |
| OBV period 135 | 68 | +4,576.09 | 1.26 | 3,188.35 |
| Threshold +0.75 | 70 | +6,587.79 | 1.40 | 3,021.18 |
| Threshold +1.25 | 71 | +673.85 | 1.04 | 3,796.11 |
| SMA 40 | 72 | +2,878.53 | 1.16 | 3,736.41 |
| SMA 60 | 73 | +5,702.31 | 1.32 | 3,211.75 |
| Target 2R | 75 | +1,574.13 | 1.09 | 3,987.95 |
| Target 3R | 74 | +4,626.12 | 1.25 | 4,973.31 |

All of these neighbours stay positive, but the threshold +1.25 variant is much weaker, so the result is not insensitive to the entry definition. Shorter OBV windows tested during development (60 and 75 bars, with a 1.5R target) were negative. The defaults are round values rather than the best neighbour shown.

## AI disclosure

AI assistance was used to design the strategy document, write this README and the data-fetch script, and run the validation and backtests. The reported figures are real Engine output from the commands above, checked across two runs. No exchange account, API key or live order was used.
