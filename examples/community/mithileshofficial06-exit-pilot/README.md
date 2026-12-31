# ExitPilot

**The queue holds your ETH. ExitPilot holds your price.**

If you unstake ETH, you wait in a queue and can't sell until Ethereum pays you. That can take weeks, and the price moves while you wait. ExitPilot picks which of your validators should be paid first, promises you today's price, and holds it with an equal short until the real payout.

Tested in Bytex on 100 real validators that left Ethereum in 2025, during the longest queue so far:

| | With ExitPilot | Without |
|---|---|---|
| **Got their price within 1%** | **100 of 100** | **5 of 100** |
| Lowest and highest result | -0.45% and +0.56% | -41.0% and +33.8% |
| Promised, all together (USDT) | 13,432,569.60 | 13,432,569.60 |
| Delivered, all together (USDT) | 13,449,347.40 | 12,135,815.26 |

It isn't built to make a profit. You give up any rise, and in return you keep the price you had when you decided to leave.

## How it works

**1. Pick.** Ethereum pays validators in the order of their numbers, round after round, not in the order in which they asked. On 27 October 2025, 16 validators left in the same second. Three were paid after 45.5 days, the other thirteen more than six days later, because their numbers had come up just before their ETH unlocked. The line is public, so ExitPilot can work out who should be paid first.

**2. Promise.** It notes the last ETH price before the exit is accepted and names the day on which the payout is expected.

**3. Hold.** It opens a short as large as the waiting ETH and keeps it open until Ethereum has really paid, whether that is earlier or later than expected. Then it sells the ETH and closes the short in the same minute.

![Position of the payout line in December 2025](charts/payout-line.svg)

**What the pick adds.** In the main run, the picked validator was paid 1.3 days sooner than the average of its 16, and 2.7 days sooner on the 50 days on which the choice made a difference (the first of the 16 was more than half a day ahead of the average).

## The rules

| | |
|---|---|
| Market | ETH/USDT spot in the owner's wallet, ETH/USDT perpetual on three exchanges |
| Timeframe | One-minute candles. All decisions are made when a minute has ended |
| Pick | The validator with the earliest expected payout that is at least six hours after its unlock |
| Entry | The short opens in the first full minute after the exit is accepted, at the opening price of the next candle |
| Exit | 30 minutes after the real payout, the ETH is sold and the short closed, at the opening price of the next candle |
| Size | 32 ETH for each validator, one third on each exchange. The short is never larger than the waiting ETH |
| Cash | Locked ETH can't back a short, so extra cash is needed: enough for 95% of all earlier waits of that length since January 2021 |
| Deposits | 25% of the short goes to each exchange, two hours before the exit. Every hour: below 15%, more money is sent; above 35%, the surplus goes home. The rest of the cash stays in the wallet |
| Stop order | Where 2% of the short's value is left on an exchange. If there is cash at home, a new deposit is sent and the short opens again. If not, the protection there ends and the receipt says so |
| Failed exchange | No answer, withdrawals paused, or a withdrawal more than five minutes late: everything on it is written off, and the other exchanges take over its part |

The rules were fixed before the first run in Bytex and not changed afterwards.

## Run it

You need the .NET 10 SDK. Run everything from the root of the repository. It was tested on Windows and Linux, with the same result. No account or API key is needed.

**Build**

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release
```

**A quick look, without any download.** Four owners with made-up prices, seed 2030:

```sh
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- sample
dotnet run --project src/Bytex.Cli -c Release --no-build -- --plugins examples/community/mithileshofficial06-exit-pilot/src/ExitPilot/bin/Release/net10.0 backtest --config data/exit-pilot/sample/backtest.json --output ./reports
```

**The main run.** The first command downloads 18 files (24 MB) from Binance's public archive and compares each one with its checksum. The last one recalculates all receipts from Bytex's own files and compares the run with `result.json`:

```sh
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- download
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- load
dotnet run --project src/Bytex.Cli -c Release --no-build -- --plugins examples/community/mithileshofficial06-exit-pilot/src/ExitPilot/bin/Release/net10.0 backtest --config examples/community/mithileshofficial06-exit-pilot/backtest.json --output ./reports
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- check --same-as examples/community/mithileshofficial06-exit-pilot/result.json
```

[DETAILS.md](DETAILS.md) lists the commands for everything else on this page, for example `pick`, which says which of your own validators should be paid first.

## Results

### The main run

`backtest.json` takes the first block with the most exits on each day from 25 July to 1 November 2025. It always has 16, which are treated as one owner who takes out the one validator that the rule picks. All 100 share one wallet, and up to 50 wait at the same time.

![Account value with and without ExitPilot](charts/account.svg)

Figures to check in `result.json` and `summary.txt`, all in USDT:

| | |
|---|---|
| Account value | 20,000,000.00 at the start, 20,016,777.80 at the end |
| Largest drawdown | 107,890.60 (0.54%) |
| Fees | 43,851.78 |
| Orders and fills | 836 and 833 |
| Period | 24 July 2025, 21:00 to 20 December 2025, 00:00 UTC |

Each validator's ETH is booked in at its promised price. So the account changes by exactly the difference between delivered and promised: +16,777.80.

One of the 100 receipts, validator 1321833 from the 16 of 27 October 2025:

| | USDT |
|---|---|
| **Promised:** 32 ETH at 4,162.42 | **133,197.44** |
| ETH sold on 11 December 2025 | 102,264.00 |
| Gain of the short | 31,035.20 |
| Funding received | 626.87 |
| Fees and transfers | -366.06 |
| **Delivered** | **133,560.00** (+0.27%) |
| Without protection | 102,161.74 (-23.3%) |

### An exchange fails

The main run again, but EXCHANGE2 stops answering in the crash of 10 October 2025, right after the lowest price. This was the most expensive of the moments tried. 626,418 USDT is lost, 4.7% of all promises, and shared by the validators that had a short there. The other two exchanges take over in the next minute, and all 100 stay protected until their payout.

### 369 more backtests, one for each validator

The first exit of every Monday and every Thursday from 22 May 2023 to 30 November 2026, each with its own wallet and only the cash that the rule asks for.

![Results of 369 real validators with and without ExitPilot](charts/study.svg)

| | Within 1% | Protected to the end | Lowest and highest |
|---|---|---|---|
| With ExitPilot | 361 (98%) | 361 | -6.0% and +13.6% |
| Without protection | 54 (15%) | | -38.9% and +41.8% |

Eight lost their protection early, all because ETH rose so fast that the cash ran out. [DETAILS.md](DETAILS.md) lists each of them.

### The expected day

Tested on 5,393 other validators, on 341 days that were not used to make the rule: 97.7% were paid within a day of the expected time, with a middle miss of 1.3 hours.

The weak spot is a turn that comes close to the unlock. Then a small error decides between two rounds, and the payout comes days earlier or later. That happened to 20 of the 96 validators in the groups of 2 to 7 December 2026. The promise doesn't depend on it, because the short waits for the real payout.

## Twelve predictions that are still open

For each day from 10 to 21 December 2026, the rule picked one of 16 validators that had just asked to leave. On 31 December, when this list was made, the ETH of none of them had unlocked. The first two:

| Validator | Promised price | Expected payout (UTC), give or take three days |
|---|---|---|
| [2391286](https://beaconcha.in/validator/2391286) | 1,481.59 | 5 January 2027, 10:37 |
| [1319552](https://beaconcha.in/validator/1319552) | 1,448.60 | 7 January 2027, 09:54 |

`results/open-promises.csv` has all twelve, and `results/open-forecast.csv` has the expected time for all 192 validators in these groups. Anyone can check them later.

## Limits

- **It needs a lot of cash:** 30% to 90% of the ETH's value in the 369 backtests, 37% on average.
- **Protection can end early** if ETH rises faster than in 95% of earlier waits.
- **An exchange can fail.** Then its share of the money is gone.
- **One price source.** All three exchanges use Binance's perpetual prices and funding rates. Real exchanges differ a little.
- **The owners are a model.** On 38 of the 100 days, the 16 validators had the same payout address. On the others they are treated as if they had.

## Data

| Data | Source | In this folder |
|---|---|---|
| ETH/USDT candles and funding rates | [Binance public data](https://github.com/binance/binance-public-data), CC BY-NC-SA 4.0 | Not included. `lists/downloads.csv` has the address and SHA-256 checksum of each file |
| Exits | [Xatu by ethPandaOps](https://github.com/ethpandaops/xatu-data), CC BY 4.0 | `lists/exits*.csv` |
| Payments and payout line | Ethereum's blocks, from public nodes | `lists/payments*.csv`, `lists/payout-line.csv` |
| Length of the exit queue | [validatorqueue.com](https://www.validatorqueue.com), its [history](https://github.com/etheralpha/validatorqueue-com) is under the MIT licence | `lists/queue-waits.csv` |

Built and run with Bytex 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Bytex 1.0.2, commit `0d9470cd9988c7e00a25ac668cf1ea1655908b67`, gives the same result. The runs use no random numbers, except the made-up sample with its fixed seed.

This entry was made with the help of an AI assistant (Claude), for research, code, tests and text. The numbers on this page come from the commands above and in `DETAILS.md`.
