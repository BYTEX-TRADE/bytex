# Covers the Rent

Funding is the rent on a leveraged long. This strategy holds BTCUSDT perpetual
only while the last month's price gain would have paid a month of that rent at
today's rate. When the gain no longer covers it, it moves out.

- **Market:** Binance BTCUSDT USDⓈ-M perpetual, long or flat
- **Timeframe:** 8-hour bars, one bar per funding payment
- **Format:** JSON strategy document, engine 1.0.1, no plugin

## The idea

An ordinary trend rule asks whether price went up. On a perpetual that is the
wrong question, because a long also pays funding, and funding is usually highest
when everybody is long. A 5% month is a gain when funding is 0.01% a payment
(0.9% a month) and a loss when it is 0.06% (5.4% a month).

So the hurdle is not zero. It is the rent, and it moves with the market:

```
gain = percent change in price over the last 90 bars (30 days)
rent = latest settled funding rate x 90 payments

gain >  rent   hold
gain <= rent   flat
```

When funding is negative, the long is paid to stay and the hurdle drops below
zero.

## Rules

| | |
| --- | --- |
| Enter | Market buy at the close of the bar on which `gain` rises above `rent`, only when flat |
| Exit | Market close when `gain` falls to `rent` or below |
| Stop | Stop market order 4 x ATR(21) below the fill, placed when the position opens |
| After a stop | No new entry until the gain has failed to cover the rent and then covers it again |
| Size | 2% of the free balance lost if the stop is hit, never more than 95% of the balance in notional, so no net leverage |

A bar never sees a rate that is still being settled. `LoadData` makes each
payment available one second after the hour, and the engine charges it then.

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
dotnet run --project examples/community/cdjohnel-covers-the-rent/LoadData
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/cdjohnel-covers-the-rent/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/cdjohnel-covers-the-rent/backtest.json
```

`LoadData` downloads Binance's public monthly archive (`data.binance.vision`, no
account), January 2021 to November 2026, checks every file against the SHA-256
Binance publishes beside it, and writes `./catalog-covers-the-rent`. It should
print:

```
6480 bars and 6480 funding payments written to ./catalog-covers-the-rent
Input digest eb726a288d6954dac602236e7ccf640ab925859f729501e90354884658f3389d
```

The backtest takes a few seconds and writes `./reports/covers-the-rent/result.json`.

## Result

100,000 USDT to start, 0.05% taker fee on every fill, historical funding charged,
engine defaults for fills (at most a tenth of a bar's volume, no added slippage).
There is no randomness, so no seed matters.

| Figure | Value |
| --- | ---: |
| Final account value | 143,727.14 USDT |
| Return | +43.73% |
| Maximum drawdown | 22.61% |
| Positions (closed) | 157 (157) |
| Win rate | 22.3% |
| Profit factor | 1.69 |
| Fees | 5,207.19 USDT |
| Funding | -14,110.50 USDT |
| Exits by stop | 5 |

By year: 2021 +3.7%, 2022 -10.8%, 2023 +49.3%, 2024 +18.0%, 2025 -10.3%,
2026 to November -1.7%. Nearly all of the profit comes from 2023 and 2024.

## Does the rent matter?

Setting `payments` to 0 removes the rent and leaves an ordinary trend rule with
the same stop and size. That is the control, over three lookbacks:

| Lookback | With rent | Without rent |
| --- | ---: | ---: |
| 60 bars | +6.28%, drawdown 23.25% | +17.92%, drawdown 22.81% |
| **90 bars (submitted)** | **+43.73%, drawdown 22.61%** | **+58.77%, drawdown 19.29%** |
| 120 bars | +43.21%, drawdown 19.19% | +41.11%, drawdown 16.96% |

**On this data the rent rule did not beat the plain trend.** It lost to it at
two lookbacks out of three and had the deeper drawdown at all three. The idea is
a cleaner question to ask of a perpetual, but six years of one market do not show
that it pays, and the submitted settings are not the best row in this table.

To repeat the control, add `"parameterOverrides": { "payments": 0 }` to the
strategy's `payload` in `backtest.json`.

## Limits

- One instrument and one venue. The whole period was visible while the idea was
  being chosen, so none of it is a true out-of-sample test.
- More than three out of four trades lose. The result depends on a few long holds.
- Fills are at the bar close with no added slippage. Real fills would be worse.
- The lookback matters a lot: 60 bars earned a seventh of what 90 did.
- This is an example for the engine, not trading advice.

The design, code and text were made with AI help (Claude).
