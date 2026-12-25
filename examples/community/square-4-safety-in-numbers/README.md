# Safety in numbers (19 dollar stablecoins, 2018-2026)

When a dollar stablecoin slips below $1, is it a bargain or is it dying? This strategy asks the other stablecoins. If
they are down too, it buys. If the coin is falling alone, it stays away.

![In May 2022 UST falls alone. In March 2023 USDC, USDP, TUSD and BUSD fall together and come back.](chart.svg)

**On Binance 10,000 USDT becomes 10,844.38 USDT (+8.61%), after 0.1% fees each way, with a maximum drawdown of
0.64%.** 243 closed trades. The test includes the coins that were delisted and UST, which collapsed.

**The same rules, unchanged, on a second exchange:** on Gate, with 22 coins of which several died, +12.26% with a
maximum drawdown of 1.39%, and a profit in every year. One of the three marks I had set for that test failed. It is
[written up below](#a-second-exchange).

Three things to know before being impressed:

- **It is rarely active.** On Binance it held something on 124 days out of 8.5 years, and it has not traded since
  March 2023. A savings account earned more. This is something for idle USDT, not a business.
- **The win rate means little.** All 243 trades on Binance won, because the strategy sells at $0.999 and nearly every
  coin came back. What matters is the few that never do. The one on Binance is UST, which it did not buy. Gate has
  more of them, and there it had 17 losing trades.
- **The two exchanges disagree on part of the idea.** On Binance lone dips earned next to nothing. On Gate they made
  money too.

## Idea

An issuer that redeems its coin at $1 gives traders a reason to buy it below $1, and [Lyons and
Viswanath-Natraj](https://www.nber.org/papers/w27136) found that this kind of arbitrage keeps the USDT peg stable.
When the backing is gone, the reason is gone too. The price of the coin alone does not tell the two apart.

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
| Stay out | If a coin that is not held closes at 0.97 or lower alone, it must close at 0.999 before it can be bought |
| Time limit | Sell after 30 days. The coin must then close at 0.999 before it can be bought again |
| Size | At most 10% of the account in one coin and 50% in total, and at most 1% of what the coin traded in the last 24 hours |

**The 10% is the real risk limit.** Any of these coins can go to zero, so the size assumes that it will: one dead coin
costs about a tenth of the account. The rule to leave comes on top and is not relied on.

It uses closing prices, not a stop order at the venue. On 4 December 2021 USDC traded at 0.20 for a moment while this
strategy held it, and closed that same candle at 0.9983. A resting stop would have sold into that.

## Result

From `result.json`, in USDT:

| Figure | Value |
| --- | ---: |
| Final balance | 10,844.38 (+8.61%) |
| Maximum drawdown | 69.37 (0.64%), on 12 March 2023 |
| Trades | 243 closed, 1 still open |
| Average trade | +0.39% after fees, median time held 9 hours, longest 19 days |
| Fees | 415.31 |
| Most invested at once | 3,901.14 |

| Year | Trades | Profit |
| --- | ---: | ---: |
| 2018 (from June) | 20 | 61.5 |
| 2019 | 178 | 480.4 |
| 2020 | 18 | 52.9 |
| 2021 | 19 | 61.3 |
| 2022 | 0 | 0 |
| 2023 | 8 | 204.6 |
| 2024 to November 2026 | 0 | 0 |

The trades bunch together: they fall into 64 separate episodes, and the single best one, the bank run of March 2023,
made 205 of the 861 USDT. The trade still open is 17 USDSB, worth 17 USDT, left over when Binance delisted that coin.

## Does the company matter?

The same rules on Binance, buying the other kind of dip instead. Each period starts again with 10,000 USDT:

| Return (maximum drawdown) | 2018-2022, used to design it | 2023-2026, tested after |
| --- | ---: | ---: |
| **Shared dips, this entry** | **+6.57% (0.50%)** | **+1.92% (0.64%)** |
| Lone dips | +1.07% (0.44%) | -0.01% (0.36%) |
| All dips | +6.74% (0.50%) | +1.90% (0.64%) |
| Lone dips, without the rules to leave and stay out | -4.25% (7.53%) | +2.08% (3.03%) |
| All dips, without the rules to leave and stay out | +1.20% (7.54%) | +4.03% (3.03%) |

On Binance the shared dips made nearly all of the money, and adding the lone ones brought nothing. The last two rows
matter as well: **since 2023, simply buying every dip and waiting would have earned more than this entry.** USDe fell
to 0.67 and came back within hours. UST had looked much the same three years earlier and did not. Without the two
rules, the drawdown is 7.5% in the first period and 3% in the second. The strategy gives up some profit in order not
to find out which coin it is this time.

Following the first candle of every dip, before fees:

| | Dips | Back at 0.999 within 30 days | Lowest close on the way |
| --- | ---: | ---: | --- |
| Shared, 2018-2022 | 179 | 178 | 0.9578 (USDS, 2020) |
| Shared, 2023-2026 | 4 | 4 | 0.9068 (USDC, 2023) |
| Lone, 2018-2022 | 169 | 167 | 0.2458 (UST, 2022) |
| Lone, 2023-2026 | 27 | 23 | 0.6700 (USDe, 2025) |

## A second exchange

One dead coin on Binance is one example, so I ran the same rules on Gate, which listed more of the coins that failed.
The coins, the rules and three marks were written down before I looked at a price. 22 coins, September 2018 to May
2024, where Gate's archive ends:

| Gate, September 2018 to May 2024 | Return | Maximum drawdown | Trades |
| --- | ---: | ---: | ---: |
| **Shared dips, this entry** | **+12.26%** | **1.39%** | 941 |
| Shared dips, without the rules to leave and stay out | +12.81% | 9.49% | 1,830 |
| Lone dips | +4.96% | 0.42% | 585 |
| All dips | +13.30% | 1.39% | 1,175 |

| Mark set beforehand | Outcome |
| --- | --- |
| A profit | Passed: 1,225.80 USDT, and a profit in each of the seven years |
| Still a profit without the best coin | Passed: 960 USDT without USDG |
| No trade worse than -3% | **Failed**: USDN lost 8.6% and SUSD 6.6% |

What I take from it:

- **The rules to leave and stay out earn their place.** They cost half a percent of profit and cut the drawdown from
  9.49% to 1.39%.
- **The size limit did its job.** The worst trade was USDN, the coin that later fell to 0.03. It lost 52 USDT, half a
  percent of the account.
- **"Lone dips are worse" is not confirmed.** They made money on Gate, +0.30% a trade against +0.37%, and just as many
  of them came back within 30 days: 92% of either kind. Shared dips were simply more frequent and somewhat better.

Gate's coins are thinly traded, half of the trades were smaller than 125 USDT, and 777 of the 5,978 fills came from
the market jumping past a resting order. Trust the drawdown and the failed mark more than the exact return.

## Other settings

One setting changed at a time, shared dips only, on Binance:

| Change | 2018-2022 | 2023-2026 |
| --- | ---: | ---: |
| None | +6.57% | +1.92% |
| Buy from 0.3% below $1 instead of 0.5% | +4.47% | +1.98% |
| 0.75% | +5.33% | +1.89% |
| 1% | +4.53% | +1.42% |
| Sell at 0.998 instead of 0.999 | +6.08% | +1.99% |
| Sell at 1.000 | +6.07% | +1.77% |
| At least three other coins instead of two | +5.78% | +1.92% |
| Buy order valid for 15 minutes instead of 60 | +6.44% | +1.92% |
| Leave at 0.95 instead of 0.97 | +6.68% | +1.92% |
| Leave at 0.985 | +6.08% | +1.92% |

All of them made money in both periods. I kept the 0.5% that was fixed before the test, although 0.3% did better after
2023.

## How it was tested

1. The coins came first: every dollar coin with a USDT pair in Binance's archive, delisted ones included, none dropped
   for its result.
2. The rules were designed on data up to the end of 2022, which includes the collapse of UST. I tried buying all dips
   at three depths with and without waiting for a rise, then limit orders with and without an exit at 0.95, then
   shared against lone, then larger and smaller positions.
3. I wrote down the final rules and what would count as a pass: a profit, still a profit without the best coin, and no
   trade worse than -3%. Then I ran 2023-2026 once, in a simple simulation outside the Engine. It passed all three.
4. The Engine runs came after that.
5. **Then I found a hole and closed it.** The first version of this entry only gave up on a coin that fell alone while
   it was held. A coin that collapsed while nobody held it could still be bought at the next shared dip. The rule to
   stay out fixes that. The first version had made 4 such buys on Binance. Without them the result went from 10,855.46
   to 10,844.38 USDT. It also made the comparison less flattering: lone dips had lost 3.54% since 2023, and with the
   new rule they end level.
6. The Gate test came last, with that rule in it. I ran it in the simulation first, which showed +19.3% because it
   fills more generously, and failed the same mark. The tables above are from the Engine.

The later years are not a blind test. I knew from the news that USDC, TUSD, FDUSD and USDe had slipped and recovered,
and which of the coins on Gate had died.

## Reproduce

Engine 1.0.1, commit `0cc833d`. Run from the repository root with the .NET 10 SDK. `check.py` needs Python 3 and
nothing else (the command may be `python3` on Linux and macOS).

```sh
dotnet build src/Bytex.Cli
dotnet build examples/community/square-4-safety-in-numbers
dotnet run --no-build --project examples/community/square-4-safety-in-numbers -- community-data
dotnet run --no-build --project src/Bytex.Cli -- --plugins examples/community/square-4-safety-in-numbers/bin/Debug/net10.0 backtest --config examples/community/square-4-safety-in-numbers/backtest.json --output ./reports
python examples/community/square-4-safety-in-numbers/check.py community-data reports/square-4-safety-in-numbers/result.json
```

The third command downloads the candles in one to two minutes. The backtest reads 1.48 million of them and takes about
a minute.

The tests run the strategy in the Engine on made-up prices:

```sh
dotnet test examples/community/square-4-safety-in-numbers/tests
```

There are 12. They cover buying, selling, leaving, staying out, the time limit, the size limits and what is remembered
after a restart. One changes the prices after a decision and checks that the decision stays the same. I also broke the
strategy on purpose in 12 ways, and the tests noticed every one.

To reproduce the comparison tables, run the same `backtest` command with `compare.json`. It makes 30 runs, takes about
ten minutes and prints one table per currency. The one marked `(USDT)` is the account, and it is also in
`batch_USDT.csv`. It uses two runs at a time; set `maxParallel` to 1 if memory is short.

The Gate table needs its own download of about a minute, and its four runs take about ten:

```sh
dotnet run --no-build --project examples/community/square-4-safety-in-numbers -- community-data/gate gate
dotnet run --no-build --project src/Bytex.Cli -- --plugins examples/community/square-4-safety-in-numbers/bin/Debug/net10.0 backtest --config examples/community/square-4-safety-in-numbers/gate.json --output ./reports/gate
python examples/community/square-4-safety-in-numbers/check.py community-data/gate reports/gate/safety-gate-000/result.json
```

- **Data:** Binance's public archive, no key. Every monthly file is checked against Binance's own checksum. The
  download prints one SHA-256 over all 19 CSV files:
  `6b34b78d2b3174f0c6d3852056bc5b6ba397c9e44f1d84762543f7e6215607c9`. The candles are not included here.
- **Coins:** TUSD, PAX, USDC, USDS (Stably, 2019-2020), USDSB, BUSD, DAI, SUSD, USDP, UST, FDUSD, XUSD, USD1, BFUSD,
  USDe, U, RLUSD, USDS (the 2026 coin of that name) and RWUSD. PAX and USDP are one coin before and after its new
  name. Left out: USTC, which is UST after its collapse and no longer aims at $1, and the tickers FRAX and USDEB, which
  are not dollar coins on Binance.
- **Gate's data:** its public archive at `download.gatedata.org`, no key, 5-minute candles joined into 15-minute ones.
  Gate writes no candle when nothing trades, so gaps of up to a day are filled with flat ones, as Binance does. It
  publishes no checksums. The SHA-256 over the 22 files is
  `abae15934703d2df4f45e155d1dee381e0b29f982be01f08b4c7311c6a3393be`.
- **Gate's coins:** USDC, TUSD, PAX, USDP, DAI, UST, BUSD, SUSD, HUSD, FRAX, USDD, FDUSD, PYUSD, USDN, FEI, OUSD,
  CUSD, CRVUSD, USDG, BAC, ESD and DSD. Left out: USTC as above, and the tickers IRON and VAI, whose first week traded
  at 5.30 and 2.52, so they were not the dollar coins of that name.
- **Assumptions:** 10,000 USDT cash account, 0.1% fee, no random seed. `barExecution: ohlcPath`, and one order may
  take at most 10% of a candle's volume. All coins use the same step sizes, because Binance no longer describes the
  delisted ones: price 0.00001, quantity 1.
- **`result.json` is trimmed.** `trim_result.py` keeps the last equity point of each day. Every other value is as the
  Engine wrote it.

### The independent check

`check.py` uses no Engine code. It works out every shared dip from the CSV files, and every one is accounted for: the
246 buy orders are all on one, at the closing price, and it gives the reason for each one that was not bought. No fill
is better than its candle. Adding up the 688 fills gives the Engine's final balance to the cent. The same holds for
the 1,031 buy orders and 5,978 fills on Gate. Given the result of the first version, it reports the 4 buys that should
not have happened.

## Limits

- A coin can also die while the others are down. That is how the strategy came to hold USDN on Gate.
- What the other coins say is weaker evidence than I expected: lone dips earned next to nothing on Binance, but nearly
  as much per trade as shared ones on Gate.
- March 2023 was a shared dip and also a real problem at USDC's issuer. The strategy bought it, and it came back
  because the bank's depositors were rescued. It could have gone the other way, which is what the 10% limit is for.
- It compares prices in USDT, so it also trusts USDT. If USDT itself failed, the other coins would rise, and the
  account is held in the coin that failed.
- Binance took USDC, TUSD and USDP off the exchange from late September 2022 to March 2023. No position was open at
  the time, but the strategy does not plan for a delisting.
- The Engine fills from candles, not from a recorded order book, and thin coins are the least certain part. The 1%
  volume limit is there for that.
