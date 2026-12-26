# Cloud trend CCI pullback (cunong05)

Long-only pullback strategy for BTC/USDT on one-hour bars, as a version 2
strategy document (`strategy.json`). The idea is to separate *where* trading is
allowed from *when* to enter: the Ichimoku cloud and ADX decide whether the
market is in an uptrend worth buying, and CCI decides whether a dip inside that
trend has just turned back up.

## Rules

- **Market and timeframe:** OKX BTC-USDT spot, 1-hour bars
  (`bx-market:v2/OKX/BTC-USDT`).
- **Trend gate (all must hold):** close above the Ichimoku cloud top
  (9/26/52, cloud as it applies to the current bar), conversion line above the
  base line, and ADX(14) at or above 18.
- **Entry:** CCI(20) crosses back above -100 on a bar close while the trend
  gate holds. Market buy, only when flat.
- **Position sizing:** risk 1% of the account per trade, measured against the
  stop price (cloud bottom at entry).
- **Exit:** protective stop under the cloud bottom, offset a further 2 ATR(14)
  below it; target at 2.5R; once the trade is 1R in profit the stop trails to
  breakeven. No time stop. After a position closes the strategy returns to the
  entry phase and can trade again.
- **Parameters:** `cciPeriod` 20, `cciTrigger` -100, `adxMin` 18, `atrMult` 2,
  `riskPct` 1. These are the values in the submitted document; the backtest
  configuration applies no overrides.

## Data

Public OKX history candles, no API key: BTC-USDT 1H from 2024-01-01 00:00 UTC
to 2025-12-31 23:00 UTC, 17,544 bars. `fetch-data.py` in this directory
downloads exactly that window from
`https://www.okx.com/api/v5/market/history-candles` and writes
`timestamp,open,high,low,close,volume` CSV with millisecond timestamps. The
CSV I ran has SHA-256
`2ee4b25f309c6bd13a35a68ba91b2e2edcaee37fa11c211e6814458a92c96430`.
The data itself is not committed; anyone can re-fetch it with the script.

## Reproduce

From the repository root, with the .NET 10 SDK installed. Engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`.

```sh
python3 examples/community/cunong05-cloud-cci-pullback/fetch-data.py ./btcusdt-1h.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/cunong05-cloud-cci-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/cunong05-cloud-cci-pullback/backtest.json --output ./reports
```

The validator reports `valid (0 warnings)`. The backtest configuration
(`backtest.json`) starts with 100,000 USDT and 0 BTC in a cash account on the
simulated OKX venue; fills, fees and slippage are the Engine's defaults for
that venue. It writes `reports/cunong05-cloud-cci-pullback/result.json`; the
submitted `result.json` is that file from my run.

## Results to check

From `result.json` (USDT): 17,544 iterations, 78 orders, 26 positions
(26 closed, 0 open), win rate 30.8% (8 winners, 18 losers), ending balance
117,240.66 USDT, total PnL +17,240.66 USDT (+17.24%), fees 3,094.89 USDT,
maximum drawdown 9,350.46 USDT (7.44%), Sharpe 0.74, profit factor 1.91,
expectancy 663.10 USDT per position. Average position duration was about
8.2 days. Past backtest performance is not a promise of future results; the
drawdown is the number to look at before the PnL.

AI tools were used to write this strategy and README. I ran the validator and
the backtest myself and checked the figures above against the Engine output.
