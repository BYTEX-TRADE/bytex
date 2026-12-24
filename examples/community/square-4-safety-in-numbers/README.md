# Safety in numbers (19 dollar stablecoins, 2018-2026)

When a dollar stablecoin slips below $1, is it a bargain or is it dying? This strategy asks the other stablecoins.
If they are down too, it buys. If the coin is falling alone, it stays away.

![In May 2022 UST falls alone. In March 2023 USDC, USDP, TUSD and BUSD fall together and come back.](chart.svg)

**10,000 USDT becomes 10,855.46 USDT (+8.72%), after 0.1% fees each way, with a maximum drawdown of 0.64%.** 244 closed
trades, 243 winners. The test includes the coins that were delisted and UST, which collapsed.

Two things to know before being impressed:

- **It is rarely active.** It held something on 114 days out of 8.5 years, and it has not traded since March 2023. A
  savings account earned more. This is something for idle USDT, not a business.
- **The win rate means little.** The strategy sells at $0.999, so almost every trade ends as a small win. What matters is
  whether it avoids the one coin that never comes back. In this data there is only one such coin, UST.

## Idea

An issuer that redeems its coin at $1 gives traders a reason to buy it below $1, and
[Lyons and Viswanath-Natraj](https://www.nber.org/papers/w27136) found that this kind of arbitrage keeps the USDT peg
stable. When the backing is gone, the reason is gone too. The price of the coin alone does not tell the two apart.

The prices of the other coins help, because all of them are quoted in USDT:

- **Shared dip.** Every dollar coin is cheap at once. The likely cause is USDT, or a rush that hits the whole market.
- **Lone dip.** One coin is cheap and the others are fine. The likely cause is that coin's own issuer.

## Rules

| | |
| --- | --- |
| Market | All 19 dollar-stablecoin listings against USDT on Binance spot. Long only, no leverage |
| Candles | 15 minutes, compared five seconds after they close |
| Buy | A coin closes at 0.995 or lower **and** the median of the other coins is at 0.9975 or lower. At least two others must be trading. Limit order at the close, valid for one hour |
| Sell | Everything bought is offered at 0.999 straight away |
| Leave | If a held coin closes at 0.97 or lower while the others are no longer down, sell at market and **never buy that coin again** |
| Time limit | Sell after 30 days. The coin must then close at 0.999 before it can be bought again |
| Size | At most 10% of the account in one coin and 50% in total, and at most 1% of what the coin traded in the last 24 hours |

**The 10% is the real risk limit.** Any of these coins can go to zero, so the size assumes that it will: one dead coin costs
about a tenth of the account. The rule to leave comes on top and is not relied on.

It uses closing prices, not a stop order at the venue. On 4 December 2021 USDC traded at 0.20 for a moment while this
strategy held it, and closed that same candle at 0.9983. A resting stop would have sold into that.

## Result

From `result.json`, in USDT:

| Figure | Value |
| --- | ---: |
| Final balance | 10,855.46 (+8.72%) |
| Maximum drawdown | 69.44 (0.64%), on 12 March 2023 |
| Trades | 244 closed, 1 still open |
| Worst trade | -0.08 |
| Average trade | +0.40% after fees, median time held 9 hours, longest 19 days |
| Fees | 416.54 |
| Most invested at once | 4,303.51 |

| Year | Trades | Profit |
| --- | ---: | ---: |
| 2018 (from June) | 20 | 61.5 |
| 2019 | 178 | 480.4 |
| 2020 | 18 | 52.8 |
| 2021 | 20 | 72.3 |
| 2022 | 0 | 0 |
| 2023 | 8 | 204.8 |
| 2024 to November 2026 | 0 | 0 |

The trades bunch together: they fall into 64 separate episodes, and the single best one, the bank run of March 2023,
made 205 of the 872 USDT. The trade still open is 17 USDSB, worth 17 USDT, left over when Binance delisted that coin.

## Does the company matter?

The same rules, buying the other kind of dip instead. Each period starts again with 10,000 USDT:

| Return (maximum drawdown) | 2018-2022, used to design it | 2023-2026, tested after |
| --- | ---: | ---: |
| **Shared dips, this entry** | **+6.68% (0.50%)** | **+1.92% (0.64%)** |
| Lone dips | +1.07% (0.44%) | -3.54% (3.78%) |
| All dips | +6.74% (0.50%) | -1.69% (3.78%) |
| Lone dips, without the rule to leave | -4.25% (7.53%) | +2.08% (3.03%) |
| All dips, without the rule to leave | +1.20% (7.54%) | +4.03% (3.03%) |

Shared dips are the only choice here that made money in both periods with and without the rule to leave. The last two rows
matter as well: **since 2023, simply buying every dip and waiting would have earned more than this entry.** USDe fell to 0.67
and came back within hours. UST had looked much the same three years earlier and did not. Skipping lone dips gives up some
profit in order not to find out which one it is this time.

Following the first candle of every dip, before fees:

| | Dips | Back at 0.999 within 30 days | Lowest close on the way |
| --- | ---: | ---: | --- |
| Shared, 2018-2022 | 179 | 178 | 0.9578 (USDS, 2020) |
| Shared, 2023-2026 | 4 | 4 | 0.9068 (USDC, 2023) |
| Lone, 2018-2022 | 169 | 167 | 0.2458 (UST, 2022) |
| Lone, 2023-2026 | 27 | 23 | 0.6700 (USDe, 2025) |

## Other settings

One setting changed at a time, shared dips only:

| Change | 2018-2022 | 2023-2026 |
| --- | ---: | ---: |
| None | +6.68% | +1.92% |
| Buy from 0.3% below $1 instead of 0.5% | +4.66% | +6.88% |
| 0.75% | +5.33% | +1.89% |
| 1% | +4.53% | +1.42% |
| Sell at 0.998 instead of 0.999 | +6.17% | +1.99% |
| Sell at 1.000 | +6.29% | +1.77% |
| At least three other coins instead of two | +5.89% | +1.92% |
| Buy order valid for 15 minutes instead of 60 | +6.50% | +1.92% |
| Leave at 0.95 instead of 0.97 | +6.68% | +1.92% |
| Leave at 0.985 | +6.38% | +1.92% |

All of them made money in both periods. I kept the 0.5% that was fixed before the test, although 0.3% did better after 2023.

## How it was tested

1. The coins came first: every dollar coin with a USDT pair in Binance's archive, delisted ones included, none dropped for its
   result.
2. The rules were designed on data up to the end of 2022, which includes the collapse of UST. I tried buying all dips at three
   depths with and without waiting for a rise, then limit orders with and without an exit at 0.95, then shared against lone, then larger
   and smaller positions.
3. I wrote down the final rules and what would count as a pass: a profit, still a profit without the best coin, and no trade
   worse than -3%. Then I ran 2023-2026 once, in a simple simulation outside the Engine. It passed all three.
4. The Engine runs came after that, and the tables above are from the Engine.

The later years are not a blind test. I knew from the news that USDC, TUSD, FDUSD and USDe had slipped and recovered.

## Reproduce

Engine 1.0.1, commit `0cc833d`. Run from the repository root with the .NET 10 SDK. `check.py` needs Python 3 and nothing else
(the command may be `python3` on Linux and macOS).

```sh
dotnet build src/Bytex.Cli
dotnet build examples/community/square-4-safety-in-numbers
dotnet run --no-build --project examples/community/square-4-safety-in-numbers -- community-data
dotnet run --no-build --project src/Bytex.Cli -- --plugins examples/community/square-4-safety-in-numbers/bin/Debug/net10.0 backtest --config examples/community/square-4-safety-in-numbers/backtest.json --output ./reports
python examples/community/square-4-safety-in-numbers/check.py community-data reports/square-4-safety-in-numbers/result.json
```

The third command downloads the candles in one to two minutes. The backtest reads 1.48 million of them and takes under a minute on
an i5-7200U laptop. A second run gave the same orders, fills and balances.

To reproduce the comparison tables, run the same `backtest` command with `compare.json`. It makes 30 runs, takes about ten
minutes and prints one table. It uses two runs at a time; set `maxParallel` to 1 if memory is short.

- **Data:** Binance's public archive, no key. Every monthly file is checked against Binance's own checksum. The download prints one
  SHA-256 over all 19 CSV files: `6b34b78d2b3174f0c6d3852056bc5b6ba397c9e44f1d84762543f7e6215607c9`. The candles are not
  included here.
- **Coins:** TUSD, PAX, USDC, USDS (Stably, 2019-2020), USDSB, BUSD, DAI, SUSD, USDP, UST, FDUSD, XUSD, USD1, BFUSD, USDe, U,
  RLUSD, USDS (the 2026 coin of that name) and RWUSD. PAX and USDP are one coin before and after its new name. Left out: USTC,
  which is UST after its collapse and no longer aims at $1, and FRAX and USDEB, which are not dollar coins.
- **Assumptions:** 10,000 USDT cash account, 0.1% fee, no random seed. `barExecution: ohlcPath`, and one order may take at most 10%
  of a candle's volume. All coins use the same step sizes, because Binance no longer describes the delisted ones: price
  0.00001, quantity 1.
- **`result.json` is trimmed.** `trim_result.py` keeps the last equity point of each day. Every other value is as the Engine wrote it.

### The independent check

`check.py` uses no Engine code. It works out every shared dip from the CSV files, and every one is accounted for: the 247 buy
orders are all on one, at the closing price, and it gives the reason for each one that was not bought. No fill is better
than its candle. Adding up the 696 fills gives the Engine's final balance to the cent.

## Limits

- One dead coin is one example. That UST fell alone fits the idea, but a coin could also die while the others are down.
- March 2023 was a shared dip and also a real problem at USDC's issuer. The strategy bought it, and it came back because the
  bank's depositors were rescued. It could have gone the other way, which is what the 10% limit is for.
- It compares prices in USDT, so it also trusts USDT. If USDT itself failed, the other coins would rise, and the account is held
  in the coin that failed.
- Binance took USDC, TUSD and USDP off the exchange from late September 2022 to March 2023. No position was open at the time, but
  the strategy does not plan for a delisting.
- The Engine fills from candles, not from a recorded order book, and thin coins are the least certain part. The 1% volume limit
  is there for that.
