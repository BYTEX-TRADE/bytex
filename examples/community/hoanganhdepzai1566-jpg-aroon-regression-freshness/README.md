# Aroon regression freshness

A long-only BTCUSDT strategy for 4-hour bars. It combines two different views of trend:

- **Freshness:** Aroon Up (32) crossing above Aroon Down says the most recent extreme in the lookback window has shifted from a low to a high.
- **Direction and fit:** a 60-bar linear regression must slope upward and explain at least 35% of the variance (`R² >= 0.35`), so a fresh high inside a noisy, poorly fitting range is not enough.

The entry is deliberately infrequent. It is not an EMA crossover, a Donchian/range breakout, a Bollinger/Keltner band trade, or a parameter change to one of the shipped examples.

## Rules

Market: Binance BTCUSDT spot, 4-hour `last` bars, long only, one position at a time.

Entry, evaluated on completed bars:

1. Aroon Up (32) crosses above Aroon Down.
2. The 60-bar linear-regression slope is greater than zero.
3. Regression `R²` is at least `0.35`.
4. The 12-bar post-loss cooldown is clear.

Position sizing and exits:

- Risk sizing targets `0.75%` of the balance at the 1.5×ATR(14) stop, capped at `20%` of the free balance in notional.
- Protective stop: `1.5 × ATR(14)` below the fill.
- Target: `2R`.
- The stop moves to breakeven after `1R`.
- Time stop: 90 bars (15 days).
- After a losing position closes, no new entry for 12 bars (2 days).

## Data and assumptions

The submitted result uses public Binance monthly spot klines for BTCUSDT 4h from January 2023 through November 2026: 8,580 bars, from `2023-01-01T00:00:00Z` through the bar starting `2026-11-30T20:00:00Z`.

The archives are not redistributed in this directory. `fetch-data.py` downloads them from Binance's public data archive and builds the CSV; `data-checksums.txt` records the SHA-256 of each of the 47 monthly ZIP files used for `result.json`.

The instrument definition in `instrument.json` uses a `0.01` USDT price increment, a `0.00001` BTC size increment, and `0.1%` maker and taker fees. The backtest starts with `100,000 USDT` in a cash account and no BTC. There is no parameter override in `backtest.json`; the defaults in `strategy.json` are the tested defaults.

## Reproduce

Run from the repository root with the .NET 10 SDK:

```bash
python3 examples/community/hoanganhdepzai1566-jpg-aroon-regression-freshness/fetch-data.py
sha256sum -c examples/community/hoanganhdepzai1566-jpg-aroon-regression-freshness/data-checksums.txt --ignore-missing
```

The checksum file names the ZIP files without their `data/raw/` prefix, so check it from that directory if your `sha256sum` does not resolve the names from the repository root:

```bash
(cd data/raw && sha256sum -c ../../examples/community/hoanganhdepzai1566-jpg-aroon-regression-freshness/data-checksums.txt)
```

Then build the catalog, validate the document against it, and run the backtest:

```bash
dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/hoanganhdepzai1566-jpg-aroon-regression-freshness/instrument.json

dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file data/btcusdt-4h-2023-2026-11.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/hoanganhdepzai1566-jpg-aroon-regression-freshness/strategy.json \
  --catalog ./catalog

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/hoanganhdepzai1566-jpg-aroon-regression-freshness/backtest.json \
  --output ./reports
```

Expected validation output:

```text
Aroon regression freshness: valid (0 warnings)
```

The Engine writes `reports/aroon-regression-freshness/result.json`. The `result.json` in this directory is that Engine output from commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK `10.0.405`, Linux x86_64. A second run reproduced the same orders, positions, ending balance, fees and drawdown; only elapsed-time fields differed.

## Result

Figures a reviewer can check in `result.json` (all money values are USDT):

| Figure | Value |
| --- | ---: |
| Orders | 48 |
| Positions | 16 closed, 0 open |
| Fills | 32 |
| Winners / losers | 6 / 10 |
| Win rate | 37.5% |
| Starting balance | 100,000.00 |
| Ending balance | 101,321.74078859 |
| PnL | +1,321.74078859 (+1.32%) |
| Fees | 655.67691231 |
| Maximum drawdown | 1,498.6531989 (1.46%) |
| Profit factor | 1.39 |
| Sharpe | 0.27 |

This is a thin edge over almost four years, not a claim of live profitability. Sixteen trades is a small sample, and the strategy would have lagged simply holding BTC over much of the window while taking far less drawdown. The point of the entry is a reproducible, risk-bounded document whose rules execute as written.

## Parameter neighbourhood

One parameter was changed at a time from the defaults (Aroon 32, regression 60, `R² >= 0.35`, target 2R), with the same data, fees and starting balance:

| Variant | Positions | PnL (USDT) | Profit factor | Max drawdown (USDT) |
| --- | ---: | ---: | ---: | ---: |
| Defaults | 16 | +1,321.74 | 1.39 | 1,498.65 |
| Aroon 30 | 17 | +1,567.36 | 1.40 | 1,448.53 |
| Aroon 34 | 13 | +115.02 | 1.04 | 1,508.65 |
| Regression 50 | 7 | +472.60 | 1.31 | 1,515.90 |
| Regression 70 | 25 | -110.72 | 0.98 | 2,639.94 |
| `R² >= 0.25` | 22 | +332.47 | 1.06 | 2,400.40 |
| `R² >= 0.45` | 12 | +1,719.45 | 1.73 | 1,239.70 |
| Target 1.5R | 16 | +1,001.25 | 1.30 | 1,360.82 |
| Target 2.5R | 16 | +1,303.82 | 1.38 | 1,440.47 |

Most neighbours stay positive, but the regression-70 variant does not, and every variant has too few trades to treat the PnL as stable. No parameter was selected from a finer grid than the neighbours shown.

## AI disclosure

AI assistance was used to design the strategy document, write this README and the data-fetch script, and run the validation and backtests. The reported figures are real Engine output from the commands above, checked across two runs. No exchange account, API key or live order was used.
