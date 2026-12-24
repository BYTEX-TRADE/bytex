# Basel traffic light

A bank that trades has to say each day: "on 99 days out of 100 we will not lose more than this". Its supervisor counts
the days it was wrong. Up to 4 misses in 250 days is green, 5 to 9 is yellow, 10 or more is red. The more misses, the more
capital the bank must hold against the same position.

This strategy runs one small spot account under that rule. It forecasts the coin's bad day, counts its own misses, and
holds the largest position its capital covers. **When its forecast has been wrong too often it must hold less, whatever
the forecast now says.**

Ordinary volatility sizing trusts its estimate. This one keeps a record of how good the estimate has been, and pays for
a bad record. Nearly all the numbers are printed in the supervisors' own texts, so there is little to tune.

`BTCUSDT` spot, 1 day candles, long only, cash account, no leverage. `ETHUSDT` is the second market.

**Result: the entry FAILS. In nine years on two coins the forecast never missed often enough to leave the green zone, so
the rule that sets this entry apart never acted: it traded the same as the control that ignores the miss count.** Rules
and pass marks were published in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-basel-traffic-light)
before any market data was read for this rule.

## Rules

One decision at each daily close, from closed candles only. Orders are for the next open.

| Part | Rule |
| --- | --- |
| Forecast | the 2nd largest daily loss of the last 250 days: a 99 % one-day value at risk, never below 0.1 % |
| Stressed forecast | the largest forecast so far |
| Record | each day is graded against the forecast made the day before. A loss above it is a miss. The last 250 graded days count |
| Multiplier | 3.00 for 0 to 4 misses, then 3.40, 3.50, 3.65, 3.75, 3.85, and 4.00 from 10. It is 4.00 until 250 days have been graded |
| Charge | square root of 10, times the sum of two parts: the larger of the forecast and multiplier x its 60-day average, and the same for the stressed forecast |
| Size | equity divided by the charge, at most 95 % |
| Trade | when the holding is 5 % of equity or more away from its target, or at once when the multiplier rises and the target is lower |
| Stop | resting under the whole holding, square root of 10 x the forecast below the last close, at most 50 %. Set again at every close |
| After a stop | nothing is held until 10 further daily closes have passed |

A day is graded before its own loss enters the next forecast. The other way round, a forecast would be marked on a day it
had already seen.

The first 309 candles only build the forecasts and their averages. The record is complete 250 graded days after the first
forecast.

### What comes from the supervisors and what is ours

| Theirs | Ours |
| --- | --- |
| 99 % one-day forecast, ten-day horizon, 250 graded days | the forecast is the 2nd largest of 250 losses |
| the zones and the multipliers | the highest multiplier until the record is complete |
| the larger of the latest figure and the multiplied 60-day average, for both forecasts | the stressed forecast is the largest one so far. A bank computes it from a chosen year of stress |
| | the 95 % cap, the 5 % band, the stop and the 10 days of rest |

A bank updates its multiplier once a quarter. This strategy does it every day.

## Risk

- No borrowing. The coin is never more than 95 % of equity when an order is sized.
- The stop is at the venue from the fill on. A gap below it fills at the gap.
- A sale of part of the holding takes the stop off until the next open, and the fill puts it back.
- The rule cuts size by at most a quarter between green and red, everything else being equal. It is not an emergency
  brake.

## Pass marks

Written down before any market data was looked at for this rule, and not changed since.

Controls: **A** is the same strategy with the miss count ignored and one fixed multiplier. **B** holds a constant share of
the account. Both are set so that their average exposure equals the submitted rule's. That matching looks at the whole
run, so they are yardsticks and could not have been traded. **C** buys 95 % once and holds.

| Mark | Passes when | Result |
| --- | --- | --- |
| 1. Record keeping | a separate calculation from the candles alone gives the same daily forecast, miss count, zone and every fill | met: all 3,393 days and every fill agree on both coins |
| 2. The premise | over BTC and ETH together, the miss rate on the day after a yellow or red close is at least 1.5 times that after a green one. Fewer than 10 misses on either side is "not enough evidence" | **not enough evidence**: no day was ever yellow or red |
| 3. Against a plain holding | maximum drawdown is at least 15 % smaller than control B, relatively, on both coins | **not met** |
| 4. What the grading adds | maximum drawdown is smaller than control A on both coins, and return divided by drawdown is not lower on at least one | **not met** |
| 5. Not just cash | average exposure after the start is at least 25 % on both coins | met: 36.4 % and 30.6 % |

The mark we thought most likely to fail is 4. The record is slow, and the most it can change is a quarter of the size.

## Results

Binance daily candles, August 2017 to November 2026, 100,000 USDT to start, 0.1 % fee per fill.

### BTCUSDT: 3393 daily candles, 2017-08-18 00:00 to 2026-12-01 00:00; exposure is averaged from candle 311

| Rule | Setting | Return % | Max drawdown % | Return / drawdown | Average exposure % | Fees USDT | Fills |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| graded (submitted) | - | 234.43 | 36.45 | 6.43 | 36.37 | 754.72 | 55 |
| A ungraded, matched | multiplier 3.000001 | 234.43 | 36.45 | 6.43 | 36.37 | 754.72 | 55 |
| B constant mix, matched | weight 0.36115 | 227.86 | 39.05 | 5.84 | 36.35 | 629.61 | 50 |
| C buy 95 % and hold | - | 841.73 | 76.28 | 11.04 | 98.26 | 95.01 | 1 |
| D volatility target, matched | daily target 0.009941 | 170.08 | 34.43 | 4.94 | 36.37 | 1997.17 | 140 |
| ungraded at 3, not matched | multiplier 3 | 234.43 | 36.45 | 6.43 | 36.37 | 754.72 | 55 |

### BTCUSDT: zone at the close, and misses on the day after

| Zone | Days | Next-day misses | Rate % |
| --- | ---: | ---: | ---: |
| NoRecord | 250 | 2 | 0.80 |
| Green | 2892 | 19 | 0.66 |
| Yellow | 0 | 0 | 0.00 |
| Red | 0 | 0 | 0.00 |

| Year | graded (submitted): return %, max drawdown % | A ungraded, matched: return %, max drawdown % | B constant mix, matched: return %, max drawdown % |
| --- | ---: | ---: | ---: |
| 2017 | 0.00, 0.00 | 0.00, 0.00 | 0.00, 0.00 |
| 2018 | -10.89, 20.39 | -10.89, 20.39 | -13.98, 27.86 |
| 2019 | 36.44, 17.62 | 36.44, 17.62 | 34.38, 20.44 |
| 2020 | 66.89, 19.56 | 66.89, 19.56 | 80.75, 21.52 |
| 2021 | 29.83, 22.16 | 29.83, 22.16 | 26.35, 22.93 |
| 2022 | -27.48, 30.48 | -27.48, 30.48 | -28.82, 30.94 |
| 2023 | 44.58, 7.99 | 44.58, 7.99 | 43.63, 7.37 |
| 2024 | 40.72, 11.53 | 40.72, 11.53 | 36.85, 10.41 |
| 2025 | -0.48, 13.93 | -0.48, 13.93 | -0.60, 12.99 |
| 2026 | -13.55, 17.40 | -13.55, 17.40 | -10.71, 15.34 |

### ETHUSDT: 3393 daily candles, 2017-08-18 00:00 to 2026-12-01 00:00; exposure is averaged from candle 311

| Rule | Setting | Return % | Max drawdown % | Return / drawdown | Average exposure % | Fees USDT | Fills |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| graded (submitted) | - | 191.07 | 34.53 | 5.53 | 30.63 | 1099.11 | 83 |
| A ungraded, matched | multiplier 3 | 191.06 | 34.53 | 5.53 | 30.63 | 1099.11 | 83 |
| B constant mix, matched | weight 0.304671 | 159.14 | 38.29 | 4.16 | 30.63 | 753.41 | 69 |
| C buy 95 % and hold | - | 247.25 | 79.45 | 3.11 | 96.18 | 95.06 | 1 |
| D volatility target, matched | daily target 0.01125 | 123.96 | 34.28 | 3.62 | 30.63 | 1606.81 | 123 |
| ungraded at 3, not matched | multiplier 3 | 191.07 | 34.53 | 5.53 | 30.63 | 1099.11 | 83 |

### ETHUSDT: zone at the close, and misses on the day after

| Zone | Days | Next-day misses | Rate % |
| --- | ---: | ---: | ---: |
| NoRecord | 250 | 3 | 1.20 |
| Green | 2892 | 21 | 0.73 |
| Yellow | 0 | 0 | 0.00 |
| Red | 0 | 0 | 0.00 |

| Year | graded (submitted): return %, max drawdown % | A ungraded, matched: return %, max drawdown % | B constant mix, matched: return %, max drawdown % |
| --- | ---: | ---: | ---: |
| 2017 | 0.00, 0.00 | 0.00, 0.00 | 0.00, 0.00 |
| 2018 | -18.36, 27.54 | -18.36, 27.54 | -27.44, 38.29 |
| 2019 | 8.04, 21.88 | 8.04, 21.88 | 3.63, 25.51 |
| 2020 | 86.12, 20.02 | 86.12, 20.02 | 94.23, 21.49 |
| 2021 | 74.64, 21.67 | 74.64, 21.67 | 78.34, 21.42 |
| 2022 | -21.46, 30.17 | -21.46, 30.17 | -23.03, 30.01 |
| 2023 | 26.89, 9.45 | 26.89, 9.45 | 24.04, 9.34 |
| 2024 | 18.10, 19.59 | 18.10, 19.59 | 15.28, 15.82 |
| 2025 | 0.78, 25.69 | 0.78, 25.69 | 3.09, 22.84 |
| 2026 | -14.41, 20.43 | -14.41, 20.43 | -12.32, 17.99 |

Robustness, not used to choose anything:

| | BTC return % | BTC max drawdown % | ETH return % | ETH max drawdown % |
| --- | ---: | ---: | ---: | ---: |
| Forecast window 125 | 85.54 | 27.83 | 68.42 | 37.23 |
| Forecast window 500 | 284.22 | 43.65 | 254.76 | 38.32 |
| Band 2 % | 222.66 | 36.83 | 160.95 | 35.12 |
| Band 10 % | 265.03 | 34.63 | 226.66 | 34.15 |

The full output is in `evidence/results/`.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
# the strategy, as a plugin
dotnet build examples/community/sireadell-basel-traffic-light/strategy -c Release -o ./data/basel-traffic-light/plugins/basel-traffic-light

# the tests. They need no data
dotnet test examples/community/sireadell-basel-traffic-light/tests -c Release

# the data: Binance's public archive, no account. Every file is checked against Binance's own SHA-256
dotnet run --project examples/community/sireadell-basel-traffic-light/tool -c Release -- binance --symbol BTCUSDT --out ./data/basel-traffic-light/binance --catalog ./data/basel-traffic-light/catalog
dotnet run --project examples/community/sireadell-basel-traffic-light/tool -c Release -- binance --symbol ETHUSDT --out ./data/basel-traffic-light/binance --catalog ./data/basel-traffic-light/catalog

# the submitted run and the second market
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/basel-traffic-light/plugins backtest --config examples/community/sireadell-basel-traffic-light/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/basel-traffic-light/plugins backtest --config examples/community/sireadell-basel-traffic-light/evidence/eth.json --output ./reports

# mark 1, for each of the two results
dotnet run --project examples/community/sireadell-basel-traffic-light/tool -c Release -- check --result reports/sireadell-basel-traffic-light/result.json --catalog ./data/basel-traffic-light/catalog --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider
dotnet run --project examples/community/sireadell-basel-traffic-light/tool -c Release -- check --result reports/sireadell-basel-traffic-light-eth/result.json --catalog ./data/basel-traffic-light/catalog --candle-series bx-candle:v2/BINANCE/ETHUSDT/day/1/last/provider

# marks 2 to 5, with the controls and the yearly tables
dotnet run --project examples/community/sireadell-basel-traffic-light/tool -c Release -- compare --catalog ./data/basel-traffic-light/catalog

# robustness
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/basel-traffic-light/plugins backtest --config examples/community/sireadell-basel-traffic-light/evidence/robustness-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/basel-traffic-light/plugins backtest --config examples/community/sireadell-basel-traffic-light/evidence/robustness-eth.json
```

## Limits

- The record remembers for 250 days, so size stays small long after a crash and misses part of a recovery.
- The stressed forecast only ever rises. After one very bad stretch the size stays lower for good.
- A good forecast still misses two or three days in 250, so the counts are small and noisy.
- Scaling one day to ten by the square root of 10 is a convention. It is too mild when bad days cluster.
- Our drawdown floor entry already used BTCUSDT candles from 2018. BTC is not an unseen market to us, though this rule was
  never run on it.
- Supervisors have since replaced this rule. The older one is used because it can be computed from one price series.

## Nearest entries

| Entry | What it does | How this differs |
| --- | --- | --- |
| #2415, #2490, #3385, #3436 | size from a volatility estimate | size also depends on how often the forecast has failed; control A isolates that |
| #3747 claim on trial | tests its claimed profit per trade and stops for good | grades a daily loss forecast and changes size in steps |
| #3844 drawdown floor (ours) | size from the gap between equity and a floor | equity history plays no part in sizing |
| #2600 drawdown brake | loss limits stand in for a drawdown stop | no loss limit; the miss count drives size |

## Sources

- Basel Committee on Banking Supervision, January 1996, "Supervisory framework for the use of backtesting in conjunction
  with the internal models approach to market risk capital requirements".
- Basel Committee on Banking Supervision, July 2009, "Revisions to the Basel II market risk framework".
- The multipliers and the 60-day rule were checked against the US version, 12 CFR 217.204, which prints the same table.

## Files

| Path | What it is |
| --- | --- |
| `strategy/BaselTable.cs`, `TrafficLight.cs` | the table and the whole rule, as plain arithmetic in `decimal` |
| `strategy/BaselTrafficLightStrategy.cs` | the orders |
| `tests/` | hand-worked closes, backtests through the Engine, the measuring code |
| `tool/` | the importer, the separate calculation and the pass marks |
| `backtest.json` | the submitted run |
| `evidence/` | the ETH run and the robustness runs |
