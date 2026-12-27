# Paid to wait

**Get out of bitcoin without selling it. One futures order turns the coin into dollars at a rate written on the ticket.**

**Status: frozen before the test.** The rules, the code, the settings and the pass marks below were committed and pushed
before any price, premium or funding file from 2024 or later was read for this entry. The results follow in a later commit.

Three things to know before reading a figure:

1. The gain is about what a 4 % dollar deposit would pay. It is measured against the same rule waiting in idle USDT.
2. The trend rule is ordinary and brings a large drawdown of its own. It is not the claim.
3. The account is kept in coins, so the Engine's `result.json` counts in coins. While the account stands still in dollars
   and bitcoin rises, `result.json` shows a fall. `check` turns every hour into dollars and shows that the two agree.

## The idea

A trend rule holds bitcoin while its price is above a long average and gets out when it falls below. Getting out normally
means selling the coin and holding a dollar token that pays nothing.

This account keeps the coin. When the rule says out, it sells one bitcoin-margined future for exactly the dollar value of its
coins. From then on the account is worth a fixed number of dollars. Futures mostly trade above spot, because buyers pay for
leverage, and that premium melts away by the delivery date. The one who sold it keeps it. So the wait is paid for, and the rate
can be read on the ticket before the order is sent.

### Why the dollars are fixed

A contract is a fixed number of dollars. Sell `N` dollars of them at the price `F0`, with `coins = N / F0`. At any price `F`:

    coins + N x (1/F - 1/F0)  =  N/F coins
    N/F coins at the price F  =  N dollars

`F` has dropped out. That is also why there is no liquidation price: the exchange asks for a few percent of `N/F` coins as
margin, and the account always holds all of `N/F`.

With numbers: 1 bitcoin at 40,000 and 400 contracts of 100 dollars sold. If bitcoin falls to 20,000 the short earns 1 coin, and
2 coins at 20,000 are 40,000 dollars. If it rises to 80,000 the short loses half a coin, and half a coin at 80,000 is 40,000
dollars. The tests run this through the Engine with a price that goes to 100 times and to a hundredth of itself, over 30 hours
and within a single one.

## Rules

`BTC` and `ETH`, one hour candles, Binance spot prices for the trend and Binance coin-margined quarterly futures for the wait.

| Part | Rule |
| --- | --- |
| Trend | at 00:00 UTC: in if the daily close is above the average of the last 200 daily closes, today's included, otherwise out |
| In | hold the coin, no position |
| Out | sell the quarterly future with the best yearly premium among those with 30 days or more left |
| Size | 99.9 % of the coins' dollar value, rounded down to whole contracts (100 dollars for BTC, 10 for ETH). The 0.1 % pays the fee and covers a slightly lower open, so the contracts are never worth more than the coins |
| Still out on delivery day | at 00:00 UTC buy the old future back and sell the next one. Delivery is at 08:00 |
| Orders | sent one second after a full hour, filled at the next candle's open |

Each coin is an account of its own. BTC does not secure ETH.

### When the market is not ready

| Case | What happens |
| --- | --- |
| The last candle of a future is over two hours old or had no trade | it is not sold |
| The market is thin and an order fills in part (at most a tenth of a candle's volume) | the rest is sent again every hour |
| No future has 30 days left | the longest one is sold, if it has two days |
| There is nothing to switch to | the old future is kept until two hours before delivery, then bought back. The coin is unhedged until a future trades again. This is tried every hour and logged |
| The trend turns on the day of a switch | one trade, not two |
| The hedge is off by more than 0.25 % of the account and at least one contract | it is corrected |

### The numbers in the rule

200 days is the best known plain trend rule and was not tuned. 30 days is where two fees and slippage begin to eat the premium.
0.1 % and 0.25 % are bookkeeping. There is no other number.

## How it is judged

- **2020 to 2023 was used to design the rule.** Everything tried on it is listed under [What was tried](#what-was-tried).
- **2024 to November 2026 is run once**, after the rules were pushed.

**Prior knowledge.** While checking that the idea is new I read the published summaries of #3763 and #3386. Both cover 2024 to
2026 and say that premiums were small in 2025 and 2026. So I was not blind to the level of the premium in the test period. I did
not read any price, premium or funding file of that period for this entry, only the names of the files. I had used spot prices of
bitcoin and other coins from these years in earlier entries with other rules.

### The arms

All use the same code, the same trend signal, the same hours and the Engine. Fees: 0.05 % on futures and 0.10 % on spot, each
with 0.02 % slippage on top.

| Arm | While out |
| --- | --- |
| **the entry**, `backtest.json` | one quarterly future sold |
| `idle` | coins sold on the spot market, USDT that earns nothing. A cash account |
| `perpetual` | the perpetual sold instead, rate floating. Until June 2026, where Binance's funding files for it end |
| `hold` | nothing, buy and hold |

The gap is the difference of the logarithms of two final dollar values, in percent, for each coin.

### Pass marks

Set from the development figures. The first is about a quarter of what development showed.

| Mark | Passes when | Development |
| --- | --- | ---: |
| 1. Paid | the mean gap over `idle`, BTC and ETH, is at least +1.50 % | +5.84 % |
| 2. Both | neither coin is below -1.00 % | +5.14 % |
| 3. Robust | the mean gap is above 0 with three times the slippage, and one hour late | +5.57 %, +5.65 % |
| 4. The ticket | with a future sold, the account at the future's price is never more than 0.5 % off the ticket, and at most 1 % of these hours were still filling | 0.43 %, 0.05 % |
| 5. The switch | tickets held to the switch fall short of the promise by at most 0.4 % on average, fees included | 0.22 % |
| 6. Risk | no liquidation, and the gap never falls more than 6 % from its best at a midnight | 0, 4.99 % |

Reported without a mark: USDT at 4 % a year, seven coins with thin futures (BNB, XRP, ADA, LINK, BCH, DOT, LTC, until August 2025,
because five of them have no quarterly future after September 2025), the trend signal used 90, 180 and 270 days late, a 100-day
average, and the perpetual.

## Development, 2020-09-07 to 2023-12-31

From the Engine. These figures were used to design the rule and prove nothing.

| BTC and ETH, equal start | Return in dollars | Maximum drawdown |
| --- | ---: | ---: |
| **Paid to wait** | +700 % | 53.9 % |
| `idle` | +657 % | 54.4 % |
| `hold` | +429 % | 78.9 % |

| Gap over the same rule in USDT | BTC | ETH | Mean | Mean against USDT at 4 % |
| --- | ---: | ---: | ---: | ---: |
| The rule | +6.53 | +5.14 | +5.84 | +0.51 |
| Three times the slippage | +6.19 | +4.95 | +5.57 | +0.24 |
| One hour late | +5.94 | +5.35 | +5.65 | +0.32 |
| 100-day average | +8.17 | +5.55 | +6.86 | +1.51 |
| Signal 90 days late | +6.43 | +2.53 | +4.48 | -0.65 |
| Signal 180 days late | +5.57 | +2.02 | +3.80 | -1.31 |
| Signal 270 days late | +6.16 | +1.26 | +3.71 | -1.95 |
| Seven thin coins, from 2021 | | | +1.92 | -4.68 |

- A late signal is paid about as well. The premium pays whoever waits. The trend rule adds nothing to it.
- 24 futures were sold and 9 of them earned money. A few long waits make the gain, and short ones lose a little, because the
  premium has no time to pay. This is not a large sample.
- Half a point of the gap is lower fees, not premium.
- The deepest fall of the gap, 5 %, was not the market. Binance's archive has no futures candles from 30 August to 1 September
  2023, and the trend turned in those two days.

### What was tried

All on data to 2023, before this version.

- The first idea was to wait in the perpetual. It made about the same on BTC, almost nothing on ETH, and lost heavily on SOL
  when funding collapsed in November 2022.
- Three waiting places (perpetual, quarterly, and quarterly only if it pays) and five trend rules (averages of 200, 100 and 50
  days, 90-day momentum, a 50/200 cross). The quarterly gained with all five on BTC and ETH.
- Quarterly futures without a trend rule: +20 % in 3.3 years. Left out because #3763 does this.
- Cashing a future early when it falls under spot looked more than twice as good and lost most of the extra when done one hour later. Dropped.
- Selling the coin's rise when premiums are high made much less than holding. Dropped.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
E=examples/community/sireadell-paid-to-wait
D=./data/paid-to-wait

# the strategy, as a plugin, and the tests, which need no data
dotnet build $E/strategy -c Release -o $D/plugins/paid-to-wait
dotnet test $E/tests -c Release

# the data: Binance's public archive, no account. Every file is checked against Binance's own SHA-256
dotnet run --project $E/tool -c Release -- binance --set main --out $D/binance --catalog $D/catalog

# the entry, and the same rule waiting in USDT
dotnet run --project src/Bytex.Cli -c Release -- --plugins $D/plugins backtest --config $E/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -c Release -- --plugins $D/plugins backtest --config $E/evidence/idle.json --output ./reports

# dollars, the replay, and the table of tickets
dotnet run --project $E/tool -c Release -- check --catalog $D/catalog --result reports/sireadell-paid-to-wait/result.json
dotnet run --project $E/tool -c Release -- tickets --catalog $D/catalog --result reports/sireadell-paid-to-wait/result.json

# the six marks, after the four other runs they need
for r in dear dear-idle late late-idle; do
  dotnet run --project src/Bytex.Cli -c Release -- --plugins $D/plugins backtest --config $E/evidence/$r.json --output ./reports
done
R=reports/sireadell-paid-to-wait
dotnet run --project $E/tool -c Release -- marks --catalog $D/catalog --run $R/result.json --idle $R-idle/result.json \
  --dear $R-dear/result.json --dear-idle $R-dear-idle/result.json --late $R-late/result.json --late-idle $R-late-idle/result.json
```

If `data.binance.vision` cannot be reached, add `--base https://s3-ap-northeast-1.amazonaws.com/data.binance.vision`, Binance's
own storage behind it.

Every other run has its file in `evidence/` and is compared with `gap --run ... --idle ...`. The thin coins read a catalog of their
own: `binance --set thin --to 2025-08 --perpetual no --out $D/binance --catalog $D/catalog-thin`.

Without a network connection, `sample` writes made-up data. It shows that the package works and says nothing about markets:

```sh
dotnet run --project $E/tool -c Release -- sample --catalog $D/offline
dotnet run --project src/Bytex.Cli -c Release -- --plugins $D/plugins backtest --config $E/evidence/offline.json --output ./reports
dotnet run --project $E/tool -c Release -- check --from 2020-08-01 --catalog $D/offline --result $R-offline/result.json
```

## Limits

- The coins are the exchange's to lose. All of them lie there as margin, in or out of a trade.
- USDT is counted as a dollar. The futures are priced in dollars and the spot market in USDT.
- The Engine has no delivery of dated futures. That is why the switch is made eight hours before it.
- Order type: `AtTheOpen` is how the Engine fills at the next open. On the exchange it would be a market order sent at the full hour.
- Selling a future against coins one holds is a known practice. New here is using it as the waiting place of a trend rule, and
  measuring that wait alone.
- Nearest entries: #3763 holds spot and sells a USDT-margined quarterly, two accounts and four fills a round, on its own. #3386
  takes the other side of the premium. #2136, #5095 and #4152 hold spot against a perpetual. None keeps the coin as margin.
