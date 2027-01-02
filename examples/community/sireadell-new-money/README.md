# New money

**Result: the entry FAILS, with 4 of 7 pass marks met. From 2022 to November 2026 it made 70.3 % after costs and funding, with a deepest fall of 37.9 %. But the
idea is wrong on this data: following only the moves *without* new contracts made 181.7 % with a smaller fall, and following every move made 326.0 %. Looking at the
contracts made things worse.**

A price can rise because people open new positions, or because those who were short give up and buy back. The chart looks the same. The number
of open futures contracts doesn't: it grows in the first case and shrinks in the second. Binance publishes that number, and I found no entry that
uses it. This one follows a four week move, up or down, only if contracts were added along the way.

## Rule

Every Sunday at midnight UTC, for each coin on its own:

1. Compare the price of its perpetual future with four weeks before.
2. Compare the number of open contracts with four weeks before. They are counted in coins. In dollars the count would rise with the price by itself.
3. If there are more contracts, hold the future in the direction of the price: long if it rose, short if it fell.
4. If there are as many or fewer, hold nothing in that coin.

Each of the twelve coins has one twelfth of the account. All trades are in Binance's perpetual futures.

## Test, fixed before the first run

The coins are the twelve futures with the most dollars traded on Binance in November 2021, the month before its record of open contracts starts
for most coins (`evidence/ranking-2021-11.csv`): BTC, ETH, SAND, 1000SHIB, MANA, GALA, SOL, BNB, XRP, AVAX, LTC and DOT. LRC would have been eighth. I left it
out because Binance has stopped trading its future. It is the only coin passed over.

The test runs from 1 January 2022 to 30 November 2026, with 100,000 USDT. Each fill costs 0.15 %: 0.05 % is Binance's fee for futures and the rest is for
slippage. Funding is charged from Binance's own record. The rule sees finished days only and its orders fill at the next open. The first decision is on
Sunday 2 January 2022, against 5 December 2021.

The count is Binance's last reading of each Sunday, at 23:55 UTC. In the engine it arrives as the close of a daily candle on a separate venue called CONTRACTS, where
nothing is traded. The price candles cover 8 hours because funding is paid every 8 hours: a position opened at midnight is then there for the payment at 08:00. A
payment is stamped one second after the hour, so that the candle ending at that moment is in first. `result.json` stamps a fill with the end of its candle, 08:00.

The parts are parts of 98 % of the account. Changes below 2 % of the account are left out, unless a position is closed entirely. A coin with a missing reading, on this Sunday
or the one four weeks before, keeps its direction. If anything is missing, the orders of that Sunday go out at the end of the next 8 hours for which every coin has a candle.

Before the first run I checked the dates in the files, not the prices or the counts. No Sunday lacks a count. Binance's monthly files miss SAND, MANA, SOL, XRP and LTC from 26
to 28 February 2022 and on 1 and 2 April 2022. So these five keep their direction on Sunday 27 February and again four weeks later, and the orders of 27 February go out on 1 March.

| Run | What it does |
| --- | --- |
| rule | follows the moves that came with more contracts |
| tired | follows only the moves that came with as many or fewer |
| any | follows every move and doesn't look at the contracts |
| no-funding | the rule without funding payments, to show what they did |
| double-cost | the rule, paying 0.30 % per fill |

Pass marks, all needed:

1. It ends ahead after costs and funding.
2. It has a better Sharpe than the moves without new contracts.
3. It has a better Sharpe than every move together.
4. It is ahead in both halves, January 2022 to June 2024 and July 2024 to November 2026.
5. Its deepest fall stays under 30 %.
6. Its daily changes have a correlation with bitcoin's of less than 0.3, either way.
7. It is still ahead at double cost.

Marks 2 and 3 are the ones that matter. Following four week moves is an old idea and may pay or not. The question here is whether the contracts tell good moves from bad ones.

I had not looked at the counts before writing this. I have used Binance's daily prices of several of these coins in other entries.

## Results

| Run | Return | First half | Second half | Deepest fall | Sharpe | With bitcoin | Fills | Fees, USDT | Funding paid, USDT |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| rule: moves with new contracts | +70.3 % | +40.4 % | +21.3 % | 37.9 % | +0.49 | -0.20 | 1525 | 25,212 | +15,083 |
| control: moves without | +181.7 % | +98.1 % | +42.2 % | 24.0 % | +0.89 | -0.25 | 1303 | 25,474 | +4,612 |
| control: every move | +326.0 % | +159.2 % | +64.3 % | 42.0 % | +0.83 | -0.25 | 1665 | 39,644 | +26,864 |
| rule without funding | +87.7 % | +50.5 % | +24.7 % | 37.3 % | +0.55 | -0.20 | 1524 | 26,911 | +0 |
| rule at double cost | +42.4 % | +28.3 % | +11.0 % | 39.7 % | +0.38 | -0.20 | 1525 | 45,795 | +14,038 |
| BTC future held, no costs | +28.9 % |  |  | 66.9 % | +0.35 |  |  |  |  |

The first half is January 2022 to June 2024. Sharpe is daily, times the square root of 365. The last figure is negative when the run was paid more funding than it paid.

The entry fails: 3 of 7 marks not met:

- PASS 1 ends ahead after costs and funding: +70.3 %
- FAIL 2 better Sharpe than the moves without new contracts: +0.49 vs +0.89
- FAIL 3 better Sharpe than every move: +0.49 vs +0.83
- PASS 4 ahead in both halves: +40.4 %; +21.3 %
- FAIL 5 deepest fall under 30 %: 37.9 %
- PASS 6 moves with bitcoin by less than 0.3 either way: -0.20
- PASS 7 still ahead at double cost: +42.4 %

What I take from it:

- The profit belongs to the old idea, following four week moves, and not to the contracts. The rule is that old idea with its better part taken out.
- The difference is on the short side. Before costs and funding, shorts made 46,944 USDT in the rule and 167,068 in the control without new contracts. When a coin had fallen for
  four weeks and contracts had closed, it fell another 1.5 % in the next week on average. With new contracts it fell 0.6 %.
- I expected the reverse, that a fall on closing contracts is nearly over. After a rise the contracts helped a little: 1.1 % in the next week with new ones, 0.9 % without. These
  averages were worked out after the runs. They explain the result and are no test of anything.
- I don't suggest turning the rule round. The control without new contracts ended ahead in both halves and its deepest fall was 24.0 %, but I only know that because I ran it here.
- It is uneven. The trades made money before costs in 2022, 2024 and 2025 and lost in 2023 and 2026, with 37,228 USDT lost in 2026 alone.
- The rule paid 25,212 USDT in fees and 15,083 in funding. Together that is more than a third of the 110,578 its trades made.
- From 9 to 18 November 2022, when FTX failed, Binance charged SOL's funding more often, every 4 and then every 2 hours. On Monday 14 November three payments fell between midnight and 08:00 and went to the old position, because the
  engine books a fill at the end of its 8 hour candle.
- The starting balance in `result.json` is 100,001 USDT. The venue that carries the counts has to hold something, and holds 1 USDT that is never used.

`result.json` is the engine's own export of the rule's run, with its two longest lists, `accounts` and `funding`, left empty by `evidence/shorten.py` because the whole file has 20 MB. Its USDT figures are `endingBalance` 170,323.97 (open positions not counted),
`totalCommissions` 25,212.01 and `maxDrawdownPercent` 39.31. The returns above come from the engine's account curve at the end of each day, open positions
at their last price. `score.py` also rebuilds each account from the fills, the candles and the funding record alone, and the two agree.

## Nearest entries

#6760 shorts the perpetuals whose traders are unusually long. It uses the ratio of long to short accounts, not how many contracts there are. #4442 ranks four perpetuals by momentum and
funding, with equal dollars long and short.

## Reproduce

Engine 1.0.3 (`3019939`), .NET 10 SDK, Python 3, an internet connection. From the repository root:

```sh
dotnet test examples/community/sireadell-new-money/tests -c Release
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/sireadell-new-money/strategy -c Release -o ./data/new-money/plugins
dotnet build examples/community/sireadell-new-money/tool -c Release
python examples/community/sireadell-new-money/prepare.py
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/new-money/plugins backtest --config examples/community/sireadell-new-money/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/new-money/plugins backtest --config examples/community/sireadell-new-money/evidence/run-tired.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/new-money/plugins backtest --config examples/community/sireadell-new-money/evidence/run-any.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/new-money/plugins backtest --config examples/community/sireadell-new-money/evidence/run-no-funding.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/new-money/plugins backtest --config examples/community/sireadell-new-money/evidence/run-double-cost.json
python examples/community/sireadell-new-money/evidence/score.py
```

`prepare.py` checks each of the 4,572 files against the SHA-256 Binance publishes, and the finished tables against `evidence/data-sha256.txt`. The full scoring output is in
`evidence/results.txt`.
