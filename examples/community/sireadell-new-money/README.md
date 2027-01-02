# New money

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

Not run yet.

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
