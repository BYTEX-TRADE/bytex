# Regression OBV reclaim

Long only community strategy by Ajengayukusu for the Bytex community strategy track, backtested on real OKX BTC-USDT hourly candles.

## Idea

A close back above the linear regression line only means something when the line itself is rising and volume is accumulating behind the move. This strategy requires all three on the same bar: the close crosses above the 30 bar linear regression value, the regression slope is positive, and the 72 bar slope of on-balance volume is positive. Price reclaim, trend direction, and volume confirmation have to agree before any order is placed.

## Market and inputs

- Instrument: BTC-USDT spot on OKX, one hour candles, last price.
- Indicators: linear regression (30) value and slope, on-balance volume with a 72 bar slope, ATR(14) for sizing and exits.
- The backtest maps the real OKX bars onto the SIM BTCUSDT instrument so the document runs unchanged in the engine.

## Entry and exit

- Entry: close crosses above the regression value on bar close, regression slope above zero, OBV slope above zero, and the cooldown gate is open. One position at a time, only when flat.
- Sizing: risk 1 percent of balance against a stop 2xATR(14) below entry, capped at 25 percent of balance.
- Exit: stop at 2xATR, target 3R, trail to breakeven after 1R, time stop after 240 bars.
- Cooldown: 30 bars after a losing close.

## Dataset

Real public market data, no credentials: OKX history candles for BTC-USDT, bar 1H, from https://www.okx.com/api/v5/market/history-candles

- File: data/okx_btcusdt_1h.csv, shipped in this folder.
- Bars: 2999 confirmed hourly bars, 2026-08-19T16:00:00Z to 2026-12-22T14:00:00Z (bar open times).
- SHA-256 of the CSV: 4c2e8355cfcfba46e04bb035bb8a0b0c355af49bc064a4be3ec6cc93bc8185e8
- Reproduce byte for byte: python3 data/fetch_data.py writes the same window from the public endpoint and prints the same checksum. This was verified by refetching the full window and comparing hashes.
- Market context: BTC fell from 68462.4 to 45488.0 over the window, down 33.6 percent. This is a long only strategy tested through a falling market, and the result below is reported after fees, exactly as the engine produced it.

## Reproduce

Engine commit a0e400c. Starting balances 1000000 USDT and 10 BTC, cash account, OHLC path execution, maker and taker fee 0.1 percent from the sample instrument.

Write the dataset into ./catalog-okx with the shipped script. It adds the SIM BTCUSDT sample instrument and imports data/okx_btcusdt_1h.csv through the engine CLI catalog import (MarketArchive writer), candle series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider, bar timestamp at bar close:

python3 examples/community/ajengayukusu-regression-obv-reclaim/data/write_catalog.py

Then:

Validate:

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ajengayukusu-regression-obv-reclaim/strategy.json

Backtest:

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ajengayukusu-regression-obv-reclaim/backtest.json --output ./reports

## Result

Validator: valid, 0 warnings.

Backtest on the real OKX dataset above: 2999 bars, period 2026-08-19T17:00:00Z to 2026-12-22T15:00:00Z in bar close time, 54 orders, 18 positions with 17 closed and 1 open at the end, 4 winners and 13 losers, win rate 23.5 percent, USDT PnL -313.25 (-0.03 percent) after 8727.67 USDT of fees, max drawdown 17023.64 USDT (1.70 percent), profit factor 1.00, expectancy -3.72. The full result.json from this run is included.

Honest reading: the strategy did not make money on this window. It preserved capital, losing 0.03 percent after fees while the market fell 33.6 percent, with a 1.70 percent max drawdown. That is the claim, nothing more.

## Robustness check

Each parameter was varied one at a time through parameterOverrides on the same real dataset and window. Every variant is reported, including the worse ones:

| Variant | Positions | USDT PnL |
| --- | --- | --- |
| Shipped (regression 30, OBV lookback 72, stop 2 ATR, risk 1 percent) | 18 | -313.25 |
| Regression period 20 | 17 | -11627.11 |
| Regression period 40 | 13 | -13607.76 |
| OBV lookback 48 | 21 | -39000.88 |
| OBV lookback 96 | 19 | -778.60 |
| Stop 1.5 ATR | 18 | -753.74 |
| Stop 3 ATR | 18 | -37872.37 |
| Risk 0.5 percent | 18 | -2557.00 |

The shipped parameters sit at the stable end of this grid, and nearby settings (OBV lookback 96, stop 1.5 ATR) stay close to breakeven after fees. Settings far from the shipped ones degrade, which is reported rather than hidden.

Reproduce any row by adding the matching parameterOverrides to the strategy payload in backtest.json, for example "parameterOverrides": { "obvLookback": 96 }, and rerunning the backtest command above.

AI disclosure: I use AI tools, and I run and verify everything myself before submitting.
