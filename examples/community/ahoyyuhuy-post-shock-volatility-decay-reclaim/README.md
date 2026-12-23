# Post-Shock Volatility-Decay Reclaim

Long-only hourly BTCUSDT strategy for the Bytex version 2 strategy-document
format. The idea is to separate three events that are often collapsed into one
signal: a volatility shock, the decay of that shock, and a price reclaim. The
strategy does not buy the shock itself and does not buy merely because ATR has
fallen; it buys only when price reclaims EMA21 after the shock has decayed and
trend filters agree.

## Market and timeframe

- Instrument: `bx-market:v2/BINANCE/BTCUSDT` (spot)
- Bars: 1-hour, last price, provider bars
- Direction: long only, one position at a time

## Entry logic

1. **Shock arms the setup.** ATR(14) must be at least 0.85% of the close and
   the 24-bar range must be at least 6 ATRs wide. That state is latched for up
   to 72 bars after the last shock bar.
2. **Volatility must decay.** ATR(14) must fall to at most 0.65% of the close,
   and the 6-bar percent slope of ATR must be below -0.2% per bar.
3. **Price must reclaim.** The hourly close crosses above EMA21 on a completed
   bar.
4. **Trend filters must agree.** ADX(14) is at least 16, +DI is above -DI, and
   EMA21 is no more than 0.75% below EMA50.
5. **Risk gates must pass.** A 24-bar cooldown follows every close, and new
   entries stop for the UTC day after a 2% realised loss.

## Exit and risk rules

- Entry is a market order sized by `riskPercent`: 1% of the balance is risked
  against the stop distance.
- The stop anchor is the lowest low of the prior 12 bars, moved a further
  0.25 ATR away.
- Target is 2R. After +1R the stop trails to breakeven.
- A 72-bar time stop closes a position that has not resolved.
- Backtest fees are deliberately explicit and conservative for this entry:
  0.1% maker and 0.1% taker. Bar execution is `ohlcPath`, limit fills are
  certain (`probFillOnLimit = 1`), slippage probability is 0, and the fill
  model seed is 42.

All thresholds above are document parameters in `strategy.json`; changing them
is a parameter override, not a code change.

## Data used for the submitted result

- Source: Binance public market-data mirror,
  `https://data-api.binance.vision/api/v3/klines` (no API key).
- Window: hourly bar open times from 2024-01-01T00:00:00Z through
  2026-12-21T23:00:00Z.
- Rows: 26,064 bars.
- CSV SHA-256:
  `b8876872161395eaaeec70883727035077636a7f5ca881818d91bad324c125c9`
- Engine commit used for the run:
  `0cc833dadc17d5e616a2109f1c7f184541184ab8`

The CSV itself is not committed. `fetch-data.py` downloads the same public
window; `instrument.json` is the catalog instrument definition used for the
import (price increment 0.01 USDT, size increment 0.00001 BTC, 0.1% fees).

## Reproduce

From the repository root:

```sh
python3 examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/fetch-data.py \
  examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/btcusdt-1h.csv
sha256sum examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/btcusdt-1h.csv

dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/catalog \
  --file examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/catalog \
  --file examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/btcusdt-1h.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/strategy.json \
  --catalog examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ahoyyuhuy-post-shock-volatility-decay-reclaim/backtest.json \
  --output ./reports
```

The engine writes
`reports/post-shock-volatility-decay-reclaim-btcusdt-1h/result.json`.
`result.json` in this directory is that file from the run reported below.
Run timestamps and elapsed time differ between runs; the trading figures
reproduce exactly.

## Reported result (USDT)

Starting balance 100,000 USDT, no starting BTC.

| Figure | Value |
| --- | ---: |
| Bars processed | 26,064 |
| Orders | 64 |
| Closed positions | 21 (10 winners, 11 losers) |
| Win rate | 47.6% |
| Ending balance | 106,673.26171741 USDT |
| Net PnL | +6,673.26171741 USDT (+6.67%) |
| Fees paid | 4,218.04471449 USDT |
| Max drawdown | 9,802.68007171 USDT (8.70%) |
| Profit factor | 1.58 |
| Sharpe / Sortino | 0.48 / 0.91 |
| Expectancy | 317.77 USDT per closed position |

This is a historical simulation, not a promise of future performance. The
drawdown is larger than the net gain, which is part of the result rather than
a detail to hide: the filters reduce shock-chasing, they do not remove risk.

## AI disclosure

AI assistance was used to design, implement, validate, and backtest this
entry. The strategy was run locally by the entrant before submission.
