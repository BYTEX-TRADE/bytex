# HMA PSAR flip

Long only trend flip strategy by Ajengayukusu for the Bytex community strategy track.

## Idea

The Hull moving average tracks trend with very little lag, and the Parabolic SAR flips direction when its accelerating stop is crossed. Either signal alone whipsaws. This strategy requires both on the same bar: the PSAR direction flips from negative to positive on a bar close while the close is already above the HMA(20). The HMA condition filters flips that happen inside a downtrend, and the PSAR flip gives a defined entry moment instead of a level that stays true for many bars.

## Market and inputs

- Instrument: SIM BTCUSDT, one minute candles, last price, provider source.
- Indicators: HMA(20), Parabolic SAR step 0.02 maximum 0.2, ATR(14) for sizing and exits.

## Entry and exit

- Entry: PSAR direction crosses above zero on bar close, close above HMA, and the cooldown gate is open. One position at a time, only when flat.
- Sizing: risk 1 percent of balance against a stop 2xATR(14) below entry, capped at 25 percent of balance.
- Exit: stop at 2xATR, target 3R, trail to breakeven after 1R, time stop after 240 bars.
- Cooldown: 30 bars after a losing close.

## Reproduce

Engine commit a0e400c. Dataset: the local synthetic sample catalog written by the engine sample catalog command, 5000 one minute bars, window 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z. This is synthetic data, not a live market claim. Starting balances 1000000 USDT and 10 BTC, cash account, OHLC path execution.

Write the sample catalog first (backtest.json reads ./catalog):

dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

Validate:

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ajengayukusu-hma-psar-flip/strategy.json

Backtest:

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ajengayukusu-hma-psar-flip/backtest.json --output ./reports

## Result

Validator: valid, 0 warnings.

Backtest on the synthetic catalog above: 5000 bars, 128 orders, 24 positions with 23 closed and 1 open at the end, 17 winners and 6 losers, win rate 73.9 percent, USDT PnL +13162.89 (+1.32 percent), realized +13780.35, unrealized -617.46, fees 11848.20 USDT, max drawdown 6213.76 USDT (0.62 percent), profit factor 2.82, expectancy 612.12. The full result.json from this run is included.

## Robustness check

The shipped parameters were not tuned on this dataset. Each parameter was varied one at a time through parameterOverrides on the same catalog and window. Every variant stayed profitable on this synthetic data:

| Variant | Positions | USDT PnL |
| --- | --- | --- |
| Shipped (HMA 20, step 0.02, maximum 0.2, stop 2 ATR) | 24 | +13162.89 |
| HMA period 10 | 24 | +15228.61 |
| HMA period 50 | 22 | +14160.60 |
| PSAR step 0.01 | 24 | +15731.00 |
| PSAR step 0.04 | 25 | +12873.42 |
| PSAR maximum 0.1 | 24 | +14425.63 |
| Stop 1.5 ATR | 28 | +10715.53 |
| Stop 3 ATR | 21 | +14752.57 |

Reproduce any row by adding the matching parameterOverrides to the strategy payload in backtest.json, for example "parameterOverrides": { "hmaPeriod": 50 }, and rerunning the backtest command above.

AI disclosure: I use AI tools, and I run and verify everything myself before submitting.
