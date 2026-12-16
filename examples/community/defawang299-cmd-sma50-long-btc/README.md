# SMA50 long-only trend filter (BTC daily)

**Author:** defawang299-cmd (document strategy, no C# plugin)

## What it does

The plainest trend filter there is, on the largest crypto market:

- daily close **above** its 50-day SMA and the book is flat → buy at market
- daily close **below** its 50-day SMA while long → close at market

No short leg, no stop, no target, no indicator stacking. One position at a time, **25 % of the account balance** per entry. When the price is under the average the strategy is simply out.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT-PERP` (`CryptoPerpetual`, swap class, 0.02% maker / 0.05% taker — OKX perp fee schedule).
- Candle series: `bx-candle:v2/SIM/BTCUSDT-PERP/day/1/last/provider` — 1-day bars.
- Data: **real** OKX public daily candles for `BTC-USDT-SWAP`, 2021-01-01 → 2026-12-16, **2,176 bars** (`GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT-SWAP&bar=1D`). The CSV and the instrument JSON are in this folder so the run can be reproduced exactly.
- Costs: taker fee on every fill (0.05%). Funding is not modelled (the catalog carries no funding-rate records for this instrument) and there are no stop-outs to model.

## Rules in full

| Piece | Definition |
| --- | --- |
| Indicator | SMA(close, 50) |
| Entry | close > SMA and flat → buy at market |
| Exit | close < SMA while long → close at market |
| Size | 25 % of balance (`percentOfBalance`) |
| Short side | none |
| Stops / targets | none — the cross back through the average is the exit |
| Evaluation | daily bar close |

## Reproduce

From the repository root:

```sh
# 1. Instrument + real OKX daily bars
dotnet run --project src/Bytex.Cli -- catalog add-instrument -p ./catalog -f ./examples/community/defawang299-cmd-sma50-long-btc/instrument_btcusdt_perp.json
tail -n +2 examples/community/defawang299-cmd-sma50-long-btc/btc_usdt_swap_1d.csv > ./btc_d1_nohdr.csv
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f ./btc_d1_nohdr.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT-PERP \
  --candle-series "bx-candle:v2/SIM/BTCUSDT-PERP/day/1/last/provider" \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 2. Validate (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/defawang299-cmd-sma50-long-btc/strategy.json --catalog ./catalog

# 3. Backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/defawang299-cmd-sma50-long-btc/backtest.json --output ./reports
```

Engine output goes to `reports/community-sma50-long-btc/result.json`; it is submitted here as `result.json`.

## Results

| Figure | Value |
| --- | --- |
| Period | 2021-01-01 → 2026-12-16 (2,176 daily bars) |
| Orders | 126 |
| Positions | 63 (all closed) |
| Win rate | 25.4 % (16 winners / 47 losers) |
| Starting balance | 1,000,000.00 USDT |
| PnL | **+468,567.25 USDT (+46.86 %)** |
| Fees | 19,543.04 USDT |
| Max drawdown | 188,142.92 USDT (17.10 %) |
| Sharpe / Sortino | 0.60 / 0.92 |
| Profit factor | 2.10 |

### Year by year (equity at the last bar of each year)

| Year | Return | Max drawdown within the year |
| --- | ---: | ---: |
| 2021 | +4.7 % | −6.2 % |
| 2022 | −12.8 % | −13.4 % |
| 2023 | +31.0 % | −3.6 % |
| 2024 | +16.5 % | −8.3 % |
| 2025 | +2.2 % | −4.9 % |
| 2026 | +1.3 % | −6.7 % |

### Honest reading

- This is a deliberately small, boring version: long-only and 25 % of balance, so it collects a fraction of what the market did and gives back part of it in the bear year. 2022 is negative (−12.8 %), and 2025–2026 are barely above zero as the average whipsaws in a range.
- The win rate is ~1 in 4 — typical for a trend filter: most exits are small losses, the few big trends carry the result.
- Only 63 round trips across six years, so the numbers describe a handful of large moves rather than a statistically dense sample.
- It is a good base to extend (add the short side, add a volatility-based size, or add a stop) rather than a finished money maker. The parameters are plain round numbers — nothing here was tuned on the data.
