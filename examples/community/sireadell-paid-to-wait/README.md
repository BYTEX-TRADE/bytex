# Paid to wait

**Get out of bitcoin without selling it. One futures order turns the coin into dollars at a rate written on the ticket.**

**Result: all six pass marks met.** From January 2024 to November 2026, waiting this way left the account 5.7 % (bitcoin) and
11.4 % (ether) above the same trend rule waiting in idle USDT. In dollars, after fees and slippage:

| January 2024 to November 2026, BTC and ETH, equal start | Return | Maximum drawdown |
| --- | ---: | ---: |
| **Paid to wait** | **+57.4 %** | **30.4 %** |
| The same rule, waiting in idle USDT | +45.2 % | 31.8 % |
| Buy and hold | +7.0 % | 60.3 % |

2020 to 2023 was used to design the rule. 2024 to November 2026 was run once after the rules were pushed:
[the frozen commit](https://github.com/Sireadell/bytex/tree/fbafa7fafff4a16ca83ac3aed29a3eab3ab20b00/examples/community/sireadell-paid-to-wait).

Four things to know before reading further:

1. **The gain is about a deposit rate, not a way to beat the market.** Had the waiting USDT earned 4 % a year, the lead would be
   about 1 % for bitcoin and 5 % for ether over the whole period. In development it was close to nothing.
2. **The trend rule is ordinary and brings the large drawdown.** It is not the claim. Signals moved by 90 or 180 days were paid
   better than the rule's own.
3. **The account is kept in coins, so the Engine's `result.json` counts in coins.** While the account stands still in dollars and
   bitcoin rises, that file shows a fall: 48 % for BTC and 54 % for ETH at the worst. `check` turns every hour into dollars and
   shows that the two agree to eight decimals.
4. **Few long waits make the money.** 8 of the 30 futures were held for 50 days or more and earned 5,297 dollars. The 20 shorter
   ones lost 282 together. Two were still open at the end.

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

## Every ticket

One line for every future sold, in dollars. The account began with 42,284 dollars in each coin.

- **Worth before**: the coins at the spot price when the trend turned down.
- **On the ticket**: the dollars written on the contracts. On the day of delivery the covered coins are worth this, before fees.
- **Delivered**: the coins at the spot price once the future was gone.
- **Earned**: delivered less worth before, all fees paid. Selling into USDT instead costs about 0.24 % for the round trip.
- **Gap**: delivered less the ticket. It is the sum of the next three columns: fees, the coins that no contract covered (whole
  contracts, and the 0.1 % left out), and the premium that was still in the future when it was bought back.

| Sold | Future | Days | Premium a year | Worth before | On the ticket | Delivered | Earned | Gap | Fees | Not covered | Premium left | Ended by |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| 2024-07-05 | BTCUSD_241227 | 9 | 10.1 % | 57050 | 59700 | 56919 | -131 | -2781 | -81 | 104 | -2803 | trend up |
| 2024-07-05 | ETHUSD_241227 | 8 | 10.3 % | 56696 | 59470 | 56829 | 133 | -2641 | -80 | 22 | -2582 | trend up |
| 2024-07-26 | ETHUSD_241227 | 1 | 11.5 % | 57588 | 60330 | 57341 | -247 | -2989 | -81 | 65 | -2973 | trend up |
| 2024-08-02 | ETHUSD_241227 | 99 | 9.1 % | 56606 | 58580 | 57637 | 1031 | -943 | -77 | 96 | -962 | trend up |
| 2024-08-04 | BTCUSD_241227 | 20 | 8.4 % | 58356 | 60200 | 58504 | 148 | -1696 | -84 | 119 | -1731 | trend up |
| 2024-08-27 | BTCUSD_241227 | 29 | 8.7 % | 57405 | 59000 | 57973 | 568 | -1027 | -82 | 84 | -1030 | trend up |
| 2024-09-26 | BTCUSD_241227 | 1 | 7.5 % | 56971 | 57900 | 57064 | 94 | -836 | -81 | 153 | -908 | trend up |
| 2024-10-01 | BTCUSD_250328 | 14 | 7.4 % | 55448 | 57300 | 55037 | -411 | -2263 | -79 | 156 | -2340 | trend up |
| 2025-02-03 | ETHUSD_250627 | 127 | 10.6 % | 55845 | 58120 | 57937 | 2092 | -183 | -77 | 55 | -162 | trend up |
| 2025-03-10 | BTCUSD_250627 | 3 | 6.6 % | 67238 | 68400 | 67152 | -86 | -1248 | -96 | 169 | -1321 | trend up |
| 2025-03-14 | BTCUSD_250627 | 1 | 6.5 % | 65094 | 66300 | 65208 | 113 | -1092 | -93 | 13 | -1013 | trend up |
| 2025-03-17 | BTCUSD_250627 | 3 | 6.5 % | 63875 | 64900 | 63940 | 65 | -960 | -92 | 136 | -1004 | trend up |
| 2025-03-21 | BTCUSD_250627 | 3 | 5.2 % | 62009 | 62800 | 61921 | -88 | -879 | -88 | 79 | -870 | trend up |
| 2025-03-29 | BTCUSD_250926 | 25 | 5.7 % | 60728 | 62300 | 60630 | -98 | -1670 | -89 | 164 | -1744 | trend up |
| 2025-06-13 | ETHUSD_250926 | 20 | 5.6 % | 57127 | 57990 | 57312 | 185 | -678 | -79 | 53 | -652 | trend up |
| 2025-07-05 | ETHUSD_251226 | 2 | 5.9 % | 55921 | 57400 | 56120 | 199 | -1280 | -78 | 101 | -1302 | trend up |
| 2025-10-18 | BTCUSD_260327 | 2 | 6.2 % | 69058 | 70800 | 68714 | -344 | -2086 | -97 | 152 | -2140 | trend up |
| 2025-10-23 | BTCUSD_260327 | 1 | 7.0 % | 68034 | 69900 | 68009 | -25 | -1891 | -96 | 161 | -1956 | trend up |
| 2025-10-31 | BTCUSD_260327 | 1 | 6.2 % | 66925 | 68500 | 66942 | 17 | -1558 | -94 | 90 | -1554 | trend up |
| 2025-11-04 | BTCUSD_260327 | 143 | 5.3 % | 65020 | 66300 | 66328 | 1308 | 28 | -76 | 53 | 51 | switch |
| 2025-11-05 | ETHUSD_260327 | 1 | 2.3 % | 73315 | 73850 | 72877 | -438 | -973 | -104 | 119 | -988 | trend up |
| 2025-11-07 | ETHUSD_260327 | 1 | 4.6 % | 70598 | 71780 | 71157 | 559 | -623 | -101 | 81 | -603 | trend up |
| 2025-11-09 | ETHUSD_260327 | 1 | 1.9 % | 70072 | 70450 | 69577 | -495 | -873 | -100 | 131 | -904 | trend up |
| 2025-11-12 | ETHUSD_260327 | 135 | 4.1 % | 66360 | 67260 | 67282 | 922 | 22 | -75 | 59 | 38 | switch |
| 2026-03-27 | BTCUSD_260626 | 91 | 1.8 % | 66364 | 66500 | 66672 | 307 | 172 | -87 | 146 | 113 | switch |
| 2026-03-27 | ETHUSD_260626 | 91 | 2.3 % | 67282 | 67590 | 67547 | 266 | -43 | -83 | 61 | -21 | switch |
| 2026-06-26 | BTCUSD_260925 | 55 | 2.2 % | 66670 | 66900 | 66688 | 19 | -212 | -101 | 163 | -274 | trend up |
| 2026-06-26 | ETHUSD_260925 | 55 | -1.4 % | 67641 | 67520 | 66993 | -648 | -527 | -115 | -178 | -234 | trend up |
| 2026-11-09 | ETHUSD_261225 |  | 8.0 % | 63618 | 64150 | 64144 | 526 | -6 | -35 | 87 | -58 | still sold |
| 2026-11-13 | BTCUSD_261225 |  | 4.1 % | 68733 | 69000 | 68923 | 190 | -77 | -40 | 50 | -88 | still sold |

**The promise was kept when the future was held.** The four tickets held to the switch came in 0.05 % below the ticket on average,
0.15 % at worst. The 24 that ended early because the trend turned up came in 2.3 % below on average and 5.1 % at worst: leave early and
the rest of the premium stays with the market. It is a premium not earned, not money lost. Compare *Earned*.

Where the lead over idle USDT comes from, in % (difference of logarithms):

| | BTC | ETH |
| --- | ---: | ---: |
| Earned on the tickets, their fees paid | +2.52 | +7.08 |
| Spot fees that the USDT account paid and this one did not | +3.48 | +2.52 |
| Orders that filled later or in parts, up or down by luck | -0.42 | +1.16 |
| **Lead** | **+5.57** | **+10.76** |
| Lead if USDT had earned 4 % a year | +1.07 | +4.72 |
| Years spent waiting | 1.15 | 1.54 |

On the tickets alone that is 2.2 % a year for bitcoin and 4.6 % for ether. For bitcoin a deposit would have paid more, and only the
saved spot fees put it ahead.

By year, in dollars:

| Year | Paid to wait | Idle USDT | Buy and hold |
| --- | ---: | ---: | ---: |
| 2024 | +69.0 % | +65.0 % | +83.8 % |
| 2025 | -7.2 % | -10.8 % | -8.2 % |
| 2026, to November | +0.4 % | -1.4 % | -36.6 % |

## Rules

`BTC` and `ETH`, one hour candles, Binance spot prices for the trend and Binance coin-margined quarterly futures for the wait.

| Part | Rule |
| --- | --- |
| Trend | at 00:00 UTC: in if the daily close is above the average of the last 200 daily closes, today's included, otherwise out |
| In | hold the coin, no position |
| Out | sell the quarterly future with the best yearly premium among those with 30 days or more left |
| Size | 99.9 % of the coins' dollar value, rounded down to whole contracts (100 dollars for BTC, 10 for ETH). The 0.1 % pays the fee and covers a slightly lower open, so that the contracts are not worth more than the coins. In the test they were at one time, by 0.05 % |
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

- **2020 to 2023 was used to design the rule.** What was tried on it is under [What was tried](#what-was-tried).
- **2024 to November 2026 was run once after the rules were pushed.** Nothing in the rules, settings or marks changed afterwards.
  What changed in the tool is in [CHANGES.md](CHANGES.md).

**Prior knowledge.** While checking that the idea is new I read the published summaries of #3763 and #3386. Both cover 2024 to
2026 and say that premiums were small in 2025 and 2026. So I was not blind to the level of the premium in the test period. Before
the freeze I read no price, premium or funding file of that period for this entry, only the names of the files. I had used spot
prices of bitcoin and other coins from these years in earlier entries with other rules.

### The arms

All use the same code, the same trend signal, the same hours and the Engine. Fees: 0.05 % on futures and 0.10 % on spot, each
with 0.02 % slippage on top.

| Arm | While out |
| --- | --- |
| **the entry**, `backtest.json` | one quarterly future sold |
| `idle` | coins sold on the spot market, USDT that earns nothing. A cash account |
| `perpetual` | the perpetual sold instead, rate floating. Until June 2026, where Binance's funding files for it end |
| `hold` | nothing, buy and hold |

`idle` buys the same coins in the last hour before the start, because the Engine cuts a spot sale to the coins it has seen bought.
That purchase is not counted. When it buys back it keeps 0.2 % of the money for the fee.

The lead over `idle` is the difference of the logarithms of the two final dollar values, in percent, for each coin. The
tool prints it as gap.

### Pass marks

Set from the development figures. The first is about a quarter of what development showed.

| Mark | Passes when | Development | Result |
| --- | --- | ---: | --- |
| 1. Paid | the mean lead over `idle`, BTC and ETH, is at least +1.50 % | +5.84 % | met: **+8.17 %** |
| 2. Both | neither coin is below -1.00 % | +5.14 % | met: **+5.57 %**, BTC |
| 3. Robust | the mean lead is above 0 with three times the slippage, and one hour late | +5.57 %, +5.65 % | met: **+8.01 %, +6.80 %** |
| 4. The ticket | with a future sold, the account at the future's price is never more than 0.5 % off the ticket, and at most 1 % of these hours were still filling | 0.43 %, 0.05 % | met: **0.22 %, 0.30 %** of 23,579 hours |
| 5. The switch | tickets held to the switch fall short of the promise by at most 0.4 % on average, fees included | 0.22 % | met: **0.05 %**, 4 tickets |
| 6. Risk | no liquidation, and the lead never falls more than 6 % from its best at a midnight | 0, 4.99 % | met: **0, 1.07 %** |

### Without a mark

| Lead over the same rule in idle USDT, % | BTC | ETH | Mean | Mean against USDT at 4 % |
| --- | ---: | ---: | ---: | ---: |
| The rule | +5.57 | +10.76 | +8.17 | +2.90 |
| Three times the slippage | +5.39 | +10.64 | +8.01 | +2.75 |
| One hour late | +5.00 | +8.59 | +6.80 | +1.53 |
| 100-day average | +8.84 | +13.84 | +11.34 | +5.93 |
| Signal 90 days late | +8.98 | +11.98 | +10.48 | +5.22 |
| Signal 180 days late | +11.98 | +12.13 | +12.06 | +7.14 |
| Signal 270 days late | +5.74 | +9.01 | +7.37 | +3.42 |
| Waiting in the perpetual, to June 2026 | +4.00 | +4.73 | +4.37 | -0.15 |
| The rule, to June 2026 | +4.90 | +9.84 | +7.37 | +2.85 |

- **The trend rule adds nothing to the pay.** Late signals were paid about as well or better, because the premium pays whoever waits.
  The account itself returned -16 %, +104 % and +7 % with signals 90, 180 and 270 days late, against +57 % with the rule. The rule's
  own +57 % is one draw from a wide range.
- The fixed rate beat the floating one. The perpetual paid no more than a 4 % deposit.
- **Seven thin coins** (BNB, XRP, ADA, LINK, BCH, DOT, LTC, 2,000 dollars each, to August 2025): all seven ahead, +12.3 % on
  average and +9.3 % against USDT at 4 %. Don't read much into it. Three quarters of the orders did not fill in full. BCH
  owes more than half of its +23 % to days in May and June 2025 when orders could hardly be filled and the price happened to
  move the right way. In March 2025 a part of BCH's old future could not be bought back before delivery. In development these
  coins were 4.7 % behind USDT at 4 %.

The thin coins end in August 2025 because five of them have no quarterly future after September 2025. All of these runs were named
before the test.

## Development, 2020-09-07 to 2023-12-31

From the Engine. These figures were used to design the rule and prove nothing.

| BTC and ETH, equal start | Return in dollars | Maximum drawdown |
| --- | ---: | ---: |
| **Paid to wait** | +700 % | 53.9 % |
| `idle` | +657 % | 54.4 % |
| `hold` | +429 % | 78.9 % |

| Lead over the same rule in USDT, % | BTC | ETH | Mean | Mean against USDT at 4 % |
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
- Half a point of the lead is lower fees, not premium.
- The deepest fall of the lead, 5 %, was not the market. Binance's archive has no futures candles from 30 August to 1 September
  2023, and the trend turned in those two days.

### What was tried

All on data to 2023, before this version.

- The first idea was to wait in the perpetual. It made about the same on BTC, almost nothing on ETH, and lost heavily on SOL
  when funding collapsed in November 2022.
- Three waiting places (perpetual, quarterly, and quarterly only if it pays) and five trend rules (averages of 200, 100 and 50
  days, 90-day momentum, a 50/200 cross). The quarterly gained with all five on BTC and ETH.
- Quarterly futures without a trend rule: +20 % in 3.3 years. Left out because #3763 does this.
- Cashing a future early when it falls under spot looked more than twice as good and lost most of the extra when done one
  hour later. Dropped.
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

The run with the March 2027 future reads a catalog of its own: add `--last-delivery 2027-03-26` and write to
`$D/catalog-march`, with `--out $D/binance-march`. Its run file is `evidence/march.json`.

Every other run has its file in `evidence/` and is compared with `gap --run ... --idle ...`. The thin coins read a catalog of their
own: `binance --set thin --to 2025-08 --perpetual no --out $D/binance --catalog $D/catalog-thin`.

Without a network connection, `sample` writes made-up data. It shows that the package works and says nothing about markets:

```sh
dotnet run --project $E/tool -c Release -- sample --catalog $D/offline
dotnet run --project src/Bytex.Cli -c Release -- --plugins $D/plugins backtest --config $E/evidence/offline.json --output ./reports
dotnet run --project $E/tool -c Release -- check --from 2020-08-01 --catalog $D/offline --result $R-offline/result.json
```

## Checked apart from the Engine

`check` shares no code with the strategy. It rebuilds both coin accounts from the fills and the candles: the Engine's curves agree at
all 25,560 hours of each coin, the largest difference being 0.00000002 coins. All 132 fills are at the open of their candle and carry
the stated fee. Its own average of the daily closes gives the same in or out at every hour, apart from 35 of 51,120 in which an order
was still filling. All 30 first sales went to the future with the best yearly premium.

In `result.json` a reviewer can look for: 132 fills, no liquidation, a total profit of 0.15617392 BTC on 1 and of
19.98379757 ETH on 18.53. The first equals 1.1562 coins at 59,612.76 dollars, 68,922.72 dollars.

## Files

| Path | What it is |
| --- | --- |
| `backtest.json`, `result.json` | the judged run and the Engine's report of it, in coins |
| `strategy/` | the plugin. `ShortBook.cs` is the hedge, `TrendRule.cs` the average, `PaidToWaitStrategy.cs` the orders |
| `tool/` | importer, made-up sample, replay, tickets and marks. It does not reference the strategy |
| `tests/` | 48 tests: hand-worked numbers, extreme prices, delivery, missing and thin futures, a turn during a switch, restart |
| `evidence/*.json` | the run file of every control |
| `evidence/dollars.csv` | both accounts in dollars, every midnight |
| `evidence/results/` | everything the tool printed. `data.txt` has a fingerprint of every series |
| `CHANGES.md` | what changed after the freeze |

## Limits

- The coins are the exchange's to lose. All of them lie there as margin, in or out of a trade.
- USDT is counted as a dollar. The futures are priced in dollars and the spot market in USDT.
- The Engine has no delivery of dated futures. That is why the switch is made eight hours before it.
- Order type: `AtTheOpen` is how the Engine fills at the next open. On the exchange it would be a market order sent at the full hour.
- If a thin market does not let the old future go before delivery, the Engine keeps it open at its last price. The exchange would
  settle it at that price. `check` counts it so. It happened once, in BCH.
- On the day of the test the next quarterly future, March 2027, was not in Binance's archive, so from 25 September 2026 only one
  was left to sell. Binance has added it since. With it the rule would have sold that one in November 2026, and the
  account would have ended at **+56.3 %** instead of +57.4 %, ahead of idle USDT by 5.44 % (BTC) and 9.54 % (ETH). All six marks are
  met that way too. The importer leaves it out, so that the judged run can be repeated. See `evidence/results/march.txt`.
- Three years and 30 tickets are few. BTC and ETH waited mostly at the same times.
- Selling a future against coins one holds is a known practice. New here is using it as the waiting place of a trend rule, and
  measuring that wait alone.
- Nearest entries: #3763 holds spot and sells a USDT-margined quarterly, two accounts and four fills a round, on its own. #3386
  takes the other side of the premium. #2136, #5095 and #4152 hold spot against a perpetual. None keeps the coin as margin.
