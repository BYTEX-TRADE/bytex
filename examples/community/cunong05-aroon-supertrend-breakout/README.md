# Aroon Supertrend breakout (cunong05)

Long-only breakout strategy for BTC/USDT on one-hour bars, as a version 2
strategy document (`strategy.json`). Three independent trend views must agree
before entry: Aroon says the recent extreme is new, Supertrend says the ATR
trend is up, and price itself must close above the prior Donchian band.

## Rules

- **Market and timeframe:** OKX BTC-USDT spot, 1-hour bars
  (`bx-market:v2/OKX/BTC-USDT`).
- **Entry (all on the same bar close):** Aroon oscillator (25) crosses above
  50, Supertrend (10, x3) direction is up, and the close is above the upper
  Donchian band of the prior 40 bars (current bar excluded). Market buy, only
  when flat.
- **Position sizing:** risk 1% of the account per trade, measured against the
  stop price (Donchian lower band at entry).
- **Exit:** protective stop under the Donchian lower band, offset a further
  0.5 ATR(14) below it; target at 2R; breakeven trail after 1R. No time stop.
- **Parameters:** `aroonPeriod` 25, `aroonTrigger` 50, `donchianPeriod` 40,
  `atrMult` 0.5, `riskPct` 1. The Donchian period was chosen after a small
  sweep on the same data (20 lost 4.22%, 40 made 5.60%; Aroon trigger 70 was
  worse at both), so treat the headline number as in-sample. The backtest
  configuration applies no overrides.

## Data

Public OKX history candles, no API key: BTC-USDT 1H from 2024-01-01 00:00 UTC
to 2025-12-31 23:00 UTC, 17,544 bars. `fetch-data.py` in this directory
downloads exactly that window from
`https://www.okx.com/api/v5/market/history-candles`. The CSV I ran has
SHA-256 `2ee4b25f309c6bd13a35a68ba91b2e2edcaee37fa11c211e6814458a92c96430`.
The data itself is not committed.

## Reproduce

From the repository root, with the .NET 10 SDK installed. Engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`.

```sh
python3 examples/community/cunong05-aroon-supertrend-breakout/fetch-data.py ./btcusdt-1h.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/cunong05-aroon-supertrend-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/cunong05-aroon-supertrend-breakout/backtest.json --output ./reports
```

The validator reports `valid (0 warnings)`. The backtest starts with
100,000 USDT and 0 BTC; fills, fees and slippage are the Engine's defaults.
`result.json` here is the Engine output from my run.

## Results to check

From `result.json` (USDT): 17,544 iterations, 153 orders, 51 positions
(50 closed, 1 still open at the end, holding 0.53938696 BTC), win rate 32.0%
of closed positions, total PnL +5,598.55 USDT (+5.60%, realized +6,055.08,
unrealized -456.54 on the open position), fees 2,892.06 USDT, maximum
drawdown 9,060.67 USDT (8.14%), Sharpe 0.35, profit factor 1.20. The ending
USDT cash balance is 58,327.27 because the open position holds BTC; total
account value including that BTC is what the PnL line measures. Past backtest
performance is not a promise of future results.

AI tools were used to write this strategy and README. I ran the validator and
the backtest myself and checked the figures above against the Engine output.
