# MA50 trend follower (BTC daily, long/short)

**Author:** defawang299-cmd (document strategy, no C# plugin)

## The idea

One rule, applied every day on the daily close of BTC-USDT perpetual:

- close **above** the 50-day SMA → be long
- close **below** the 50-day SMA → be short

The strategy is always in the market in one direction or the other (or flat for one bar while it flips). Position notional is **50% of the account balance**, so at 1x margin the account carries about half its equity as exposure. There is no separate stop: the moving-average cross itself is the exit — a price that crosses the 50-day average exits one leg and opens the next.

This is the classic time-series momentum filter on the largest crypto perpetual. It was picked because the logic is a handful of nodes (no curve-fitting), the turnover is tiny (roughly 16 round trips a year), and the short leg lets it survive a bear year instead of sitting in cash.

## Market and data

- Instrument: `bx-market:v2/SIM/BTCUSDT-PERP` (`CryptoPerpetual`, swap class, 0.02% maker / 0.05% taker — the OKX perp fee schedule).
- Candle series: `bx-candle:v2/SIM/BTCUSDT-PERP/day/1/last/provider` — 1-day bars.
- Data: **real** OKX public daily candles for `BTC-USDT-SWAP`, 2021-01-01 → 2026-12-16, **2,176 bars**, taken from `GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT-SWAP&bar=1D` (the fetched CSV is included in this folder as `btc_usdt_swap_1d.csv` and the instrument definition as `instrument_btcusdt_perp.json`).
- Costs: fills are charged the instrument's taker fee (0.05%); funding is not modelled because the catalog holds no funding-rate data for this synthetic instrument.

## Rules in full

| Piece | Definition |
| --- | --- |
| Indicator | SMA(close, 50) |
| Long entry | close > SMA **and** position flat → buy at market |
| Short entry | close < SMA **and** position flat → sell (short) at market |
| Long exit | close < SMA while long → close at market |
| Short exit | close > SMA while short → close at market |
| Size | 50% of balance (`percentOfBalance`), one position at a time |
| Stops / targets | none — the MA cross is the exit, so the strategy is always on the correct side of the average |
| Evaluation | bar close, one decision per daily bar |

Flips take two bars: the exit bar closes the old leg and the next bar opens the new one (the entry node is gated on `position.open` being false). In a 50-day trend this adds a single bar of drift, which the run below prices in.

## Reproduce

Run from the repository root.

```sh
# 1. Add the perpetual instrument definition + real OKX daily bars
dotnet run --project src/Bytex.Cli -- catalog add-instrument -p ./catalog -f ./examples/community/defawang299-cmd-ma50-trend-btc/instrument_btcusdt_perp.json
# strip the CSV header, then import:
tail -n +2 examples/community/defawang299-cmd-ma50-trend-btc/btc_usdt_swap_1d.csv > ./btc_d1_nohdr.csv
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f ./btc_d1_nohdr.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT-PERP \
  --candle-series "bx-candle:v2/SIM/BTCUSDT-PERP/day/1/last/provider" \
  --timestamp-format unix_ms --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 2. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/defawang299-cmd-ma50-trend-btc/strategy.json --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/defawang299-cmd-ma50-trend-btc/backtest.json --output ./reports
```

The engine writes `reports/community-ma50-btc-trend/result.json`; it is submitted here as `result.json`.

## What the run shows

| Figure | Value |
| --- | --- |
| Period | 2021-01-01 → 2026-12-16 (2,176 daily bars) |
| Orders | 195 |
| Positions | 98 (97 closed, 1 open at the end) |
| Win rate | 22.7 % (22 winners / 75 losers) |
| Starting balance | 1,000,000.00 USDT |
| Realized PnL | +1,316,689.86 USDT |
| Unrealized PnL (open leg) | +551,725.65 USDT |
| Total PnL | **+1,868,415.51 USDT (+186.84 %)** |
| Equity at the last bar | 2,868,415.51 USDT |
| Fees | 80,002.75 USDT |
| Max drawdown | 423,619.09 USDT (17.59 %) |
| Sharpe / Sortino | 0.71 / 1.09 |
| Profit factor | 1.65 |

Note: the summary's "end" line reports start + realized (2,316,689.86 USDT); the mark-to-market equity at the last bar is 2,868,415.51 USDT (the difference is the open leg's unrealized PnL).

### Year by year (equity at the last bar of each year)

| Year | Return | Max drawdown within the year |
| --- | ---: | ---: |
| 2021 | +26.9 % | −15.5 % |
| 2022 | −18.5 % | −28.0 % |
| 2023 | +51.0 % | −12.7 % |
| 2024 | +22.4 % | −21.2 % |
| 2025 | +10.3 % | −15.0 % |
| 2026 | +34.6 % | −17.6 % |

Five of six years positive; the one losing year is 2022, the year BTC fell from ~46k to ~16k, and the short leg limited the damage instead of letting a long-only book take the full drop.

### Long vs short

| Leg | Positions | Realized PnL | Winners |
| --- | ---: | ---: | ---: |
| Long | 51 | +1,001,423.33 | 11 |
| Short | 47 | +315,266.53 | 11 |

Both legs make money over the window, so the result is not one lucky direction. The low win rate (about one in four) is expected: a moving-average follower is right often enough on the size of its winners, not on the count of them.

### Honest reading

- Single instrument, single parameter set (MA 50) and roughly 16 round trips a year, so the sample is ~98 trades — enough to see the shape of the strategy, not enough to claim statistical certainty.
- Funding is not modelled; on a perp short leg funding is often paid to the short (a tailwind) and on a long leg paid by the long (a headwind), so the net effect on this run is unknown and left out rather than guessed.
- The worst year is 2022 at −18.5 % with a −28 % intra-year drawdown. Anyone running this needs to accept a two-bad-quarters streak without touching the parameter.
- The 50-bar SMA and the 50 % size are not the product of a search: they are the round numbers that make the behaviour legible. If you want to know whether a different pair is better, run the batch sweep on `parameterOverrides.maPeriod` and `parameterOverrides.sizePct` in `backtest.json`.
