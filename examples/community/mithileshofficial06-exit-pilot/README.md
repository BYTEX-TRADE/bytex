# ExitPilot

**The queue holds your ETH. ExitPilot holds your price, and tells you the day.**

If you run Ethereum validators and want to stop, your ETH waits in a queue. That can take weeks. You can't sell it, the price moves, and it isn't clear when you will be paid.

ExitPilot does three things: it says **which of your validators will be paid first**, **on which day**, and it **keeps today's price** for you until then.

**The day.** Real validators that were paid within a day of the forecast:

| Forecast made on the day of the exit | 5,393 validators on 341 other days | 1,600 validators in the long queue of 2025 |
|---|---|---|
| **ExitPilot** | **97.7%**, middle miss **1.3 hours** | **92.3%**, middle miss **7.0 hours** |
| The last round again, a simpler rule | 99.5%, middle miss 1.4 hours | 55.4%, middle miss 23.7 hours |
| Half a round after the ETH unlocks, a guess ([what is a round?](#the-queue-in-short)) | 26.3%, middle miss 44.3 hours | 23.4%, middle miss 60.4 hours |

On the other days, the simpler rule does slightly better, and clearly better on the few long waits among them. In the long queue the length of a round kept changing, and there ExitPilot is far ahead. But its rule was made on those days, so only the first column is an independent test.

**The price.** Tested in Bytex on 100 real validators that left in 2025, during the longest queue so far:

| | With ExitPilot | Without |
|---|---|---|
| **Got their price within 1%** | **100 of 100** | **5 of 100** |
| Lowest and highest result | -0.45% and +0.56% | -41.0% and +33.8% |
| Delivered, of 13,432,569.60 USDT promised | 13,449,347.40 | 12,135,815.26 |

It isn't built to make a profit. You give up any rise, and in return you keep the price you had when you left.

## The queue in short

Think of a postman on a very long street. Every house is a validator. The postman walks from the first house to the last and starts again, and one round takes four to ten days.

When you ask to leave, Ethereum fixes the moment at which your ETH unlocks. After that, you are paid when the postman reaches your house. If he passed just before your ETH unlocked, you wait for a whole round more.

On 27 October 2025, 16 validators left in the same second. Three were paid after 45.5 days, the other thirteen more than six days later. Everybody can see where the postman is (the "payout line" below), and ExitPilot uses that.

![Position of the payout line in December 2025](charts/payout-line.svg)

## How it works

1. **Pick.** It works out when the line will reach each of your validators and picks the one that should be paid first. In the main run it was paid 1.3 days sooner than the average of its group.
2. **Promise.** It notes the last ETH price before the exit is accepted and names the expected day.
3. **Hold.** It opens a short as large as the waiting ETH: what the ETH loses, the short gains, and the other way round. The short stays open until Ethereum has really paid, earlier or later than expected. Then the ETH is sold and the short closed in the same minute.

## Why not something simpler?

**A short by hand?** It keeps the price just as well, as long as nothing goes wrong. We tested it on the same 100 days with the same cash: no pick, all the cash on one exchange, one short, left alone until the ETH arrives.

| | ExitPilot | Plain short |
|---|---|---|
| Within 1% of the price | 100 of 100 | 100 of 100 |
| Average wait | 31.7 days | 32.7 days |
| Tells you the day | Yes | No |
| **One exchange fails in the crash of 10 October 2025** | | |
| Lost by the 30 validators that were waiting, of what they were promised | **13.0%** | **70.7%** |
| Still protected after that | 30 of 30 | 0 of 30 |

**A staking token?** If your ETH is in a token such as stETH, you can sell the token and don't need ExitPilot. The ETH of your own validator is not a token. Once the exit is accepted, you can't sell or move it until Ethereum pays you.

## The rules

| | |
|---|---|
| Market | ETH/USDT spot in the owner's wallet, ETH/USDT perpetual on three exchanges |
| Timeframe | One-minute candles. Decisions at the end of a minute, orders at the next opening price |
| Pick | The earliest expected payout that is at least six hours after the unlock |
| Entry | The first full minute after the exit is accepted |
| Exit | 30 minutes after the real payout |
| Size | 32 ETH for each validator, one third on each exchange, never more than the waiting ETH |
| Cash | Locked ETH can't back a short, so extra cash is needed: enough for 95% of all earlier waits of that length since January 2021 |
| Deposits | 25% of the short goes to each exchange. Every hour: below 15%, more is sent; above 35%, the surplus goes home. The rest of the cash stays in the wallet |
| Stop order | Where 2% of the short's value is left on an exchange. With cash at home, a new deposit is sent and the short opens again. Without, the protection there ends and the receipt says so |
| Failed exchange | No answer, withdrawals paused, or a withdrawal more than five minutes late: everything on it is written off, and the others take over its part |

The rules were fixed before the first run in Bytex and not changed afterwards.

## Run it

You need the .NET 10 SDK, no account and no API key. Run everything from the root of the repository. Windows and Linux give the same result.

**First look, without any download.** Four owners and made-up prices. After the build it takes about 15 seconds:

```sh
# Build the engine and this entry
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release
# Make the small example and run it
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- sample
dotnet run --project src/Bytex.Cli -c Release --no-build -- --plugins examples/community/mithileshofficial06-exit-pilot/src/ExitPilot/bin/Release/net10.0 backtest --config data/exit-pilot/sample/backtest.json --output ./reports
```

`reports/sample/receipts.csv` then holds one receipt for each owner.

**The submitted run,** with real prices:

```sh
# 1. Build as above
# 2. Prices: 18 files, 24 MB, each compared with its checksum
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- download
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- load
# 3. The backtest
dotnet run --project src/Bytex.Cli -c Release --no-build -- --plugins examples/community/mithileshofficial06-exit-pilot/src/ExitPilot/bin/Release/net10.0 backtest --config examples/community/mithileshofficial06-exit-pilot/backtest.json --output ./reports
# 4. Is it the submitted result? Also recalculates all 100 receipts from Bytex's own files
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- check --same-as examples/community/mithileshofficial06-exit-pilot/result.json
```

All of this takes about two and a half minutes on a Windows laptop, and half of that is building the engine. The last command prints that the two results are the same.

[DETAILS.md](DETAILS.md) has the commands for everything else on this page.

## What to check

| What | Value | Where |
|---|---|---|
| Account at the end, from 20,000,000 USDT | 20,016,777.80 USDT | `result.json`, `currencies[0].endingBalance` |
| Largest drawdown | 107,890.60 USDT (0.54%) | `currencies[0].maxDrawdown`, `maxDrawdownPercent` |
| Fees | 43,851.78 USDT | `currencies[0].totalCommissions` |
| Orders and fills | 836 and 833 | `totalOrders`, number of entries in `fills` |
| Promised and delivered | One line for each validator | `results/receipts.csv`, the same as `reports/exit-pilot/receipts.csv` |

Each validator's ETH is booked in at its promised price. So the account changes by exactly the difference between delivered and promised: +16,777.80 USDT.

**A second calculation, without Bytex and without .NET.** [check.py](check.py) needs only Python and works out all 100 receipts again from Binance's price files and the lists. It takes about 25 seconds, download included (on Windows, write `python` instead of `python3`):

```sh
python3 examples/community/mithileshofficial06-exit-pilot/check.py
```

It picks the same 100 validators, names the same days to the second, and also finds 100 of 100 within 1% with ExitPilot and 5 of 100 without. It leaves out the cost of moving the cash (3 to 168 USDT for each receipt). With that cost, no receipt is more than 0.30 USDT away from Bytex's.

## Results

**The main run.** For each day from 25 July to 1 November 2025, `backtest.json` takes the first block with the most exits, always 16. They are treated as one owner who takes out the validator that the rule picks. All 100 share one wallet, and up to 50 wait at the same time.

![Account value with and without ExitPilot](charts/account.svg)

**One receipt.** On 27 October 2025, validator 1321833 was promised 133,197.44 USDT for 32 ETH. On 11 December, the ETH sold for only 102,264.00, but the short had gained 31,035.20. With funding, fees and transfers, 133,560.00 was delivered: +0.27% instead of -23.3%.

**369 more backtests,** the first exit of every Monday and Thursday from 22 May 2023 to 30 November 2026, each with its own wallet and only the cash that the rule asks for: 361 (98%) got their price within 1%, against 54 (15%) without protection. Eight lost their protection early, because ETH rose so fast that the cash ran out. The lowest and highest results were -6.0% and +13.6%.

![Results of 369 real validators with and without ExitPilot](charts/study.svg)

## Twelve predictions that are still open

For each day from 10 to 21 December 2026, the rule picked one of 16 validators that had just asked to leave. This list was made on 31 December, before any of their ETH had unlocked. The first two:

| Validator | Promised price | Expected payout (UTC), give or take three days |
|---|---|---|
| [2391286](https://beaconcha.in/validator/2391286) | 1,481.59 | 5 January 2027, 10:37 |
| [1319552](https://beaconcha.in/validator/1319552) | 1,448.60 | 7 January 2027, 09:54 |

All twelve are in `results/open-promises.csv`. Anyone can check them later.

## Limits

- **It needs a lot of cash:** 30% to 90% of the ETH's value in the 369 backtests, 37% on average.
- **Protection can end early** if ETH rises faster than in 95% of earlier waits.
- **An exchange can fail.** Then its share of the money is gone, as shown above.
- **The day is less exact for long waits.** If the ETH unlocks more than 20 days after the exit, the margin is three days. Of 176 such validators in the test, 97.7% were paid within it, but only 46.6% within one day.
- **A simpler rule for the day is sometimes better.** ExitPilot expects the length of a round to go on changing. Where that is wrong, just repeating the last round does better, as the first table shows. DETAILS.md compares the rules for long waits too.
- **A turn close to the unlock is hard to call.** A small error then decides between two rounds, as for 20 of the 96 validators in the groups of 2 to 7 December 2026. The price doesn't depend on it.
- **One price source.** All three exchanges use Binance's perpetual prices and funding rates.
- **The owners are a model.** Only on 38 of the 100 days did the 16 validators have the same payout address.

## Data and versions

Binance's public prices are not in this folder, only their addresses and checksums. The exits, payments and the payout line come from public Ethereum data and are in `lists/`. DETAILS.md names all sources and licences.

Built and run with Bytex 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Bytex 1.0.2, commit `0d9470cd9988c7e00a25ac668cf1ea1655908b67`, and Bytex 1.0.3, commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`, give the same result. No random numbers, except in the made-up sample with its fixed seed.

This entry was made with the help of an AI assistant (Claude), for research, code, tests and text. The numbers on this page come from the commands above and in `DETAILS.md`.
