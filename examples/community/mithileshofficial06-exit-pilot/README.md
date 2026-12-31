# ExitPilot

**The queue holds your ETH. ExitPilot holds your price.**

If you unstake ETH, you join a queue and can't sell until Ethereum pays you. That can take weeks, and the price moves while you wait. ExitPilot does three things about it:

1. **Pick.** Ethereum pays validators in the order of their numbers, round after round. ExitPilot works out when the line will reach each of your validators and picks the one that should be paid first.
2. **Promise.** It notes the last ETH price before the exit is accepted and names the day on which the payout is expected.
3. **Hold.** It opens a short as large as the waiting ETH and keeps it open until Ethereum has really paid. Then it sells the ETH and closes the short in the same minute.

It isn't built to make a profit. You give up any rise, and in return you keep the price you had when you decided to leave.

![Results of 369 real validators with and without ExitPilot](charts/study.svg)

Each of these 369 validators really left Ethereum, and each one is a backtest of its own in Bytex. With ExitPilot, 361 of them got within 1% of the price on the day of their exit. Without it, 54 did.

## The payout line

On 27 October 2025, 16 validators left Ethereum in the same second. Three were paid after 45.5 days, the other thirteen more than six days later. The numbers of the thirteen had come up just before their ETH unlocked, so they had to wait for the next round.

![Position of the payout line in December 2025](charts/payout-line.svg)

The line is public, and its speed changes slowly. That makes the payout day predictable, already on the day of the exit. On 341 days that were not used to make the rule (5,393 validators):

| | Result |
|---|---|
| Middle miss between the expected and the real time | 1.3 hours |
| Paid within a day of the expected time | 97.7% |
| The pick was paid sooner than the average of its block | on 97.4% of the days |

The short never relies on the expected day. It stays open until the real payout.

## The strategy

| | |
|---|---|
| Market | ETH/USDT spot in the owner's wallet, ETH/USDT perpetual on three exchanges |
| Candles | One minute. All decisions are made when a minute has ended |
| Entry | The short opens in the first full minute after the exit is accepted, at the opening price of the next candle |
| Exit | 30 minutes after the real payout, the ETH is sold and the short closed, at the opening price of the next candle |
| Size | 32 ETH for each validator, one third on each exchange. The short is never larger than the waiting ETH |
| Deposits | 25% of the short goes to each exchange two hours before the exit. Every hour: below 15%, more money is sent; above 35%, the surplus goes home. The rest of the cash stays in the wallet |
| Stop order | Where 2% of the short's value is left on an exchange. If there is cash at home, a new deposit is sent and the short opens again. If not, the protection there ends and the receipt says so |
| Failed exchange | No answer, withdrawals paused, or a withdrawal more than five minutes late: no more money goes there, everything on it is written off, and the other exchanges take over its part |
| Too little cash | If the wallet can't pay the deposits, there is no promise |

The rules were fixed before the first run in Bytex and not changed afterwards.

**The pick.** The next round takes as long as the last one, plus the difference between the last round and the average of the last six, divided by 2.5. The strategy takes the validator with the earliest expected payout that is at least six hours after its unlock. The margin is one day if the ETH unlocks within 20 days, and three days otherwise. A validator that was never paid counts as coming right after the highest number reached so far.

**The cash.** Locked ETH can't back a short, so you need extra money. The guide looks at every wait of the same length since January 2021 that had already ended, and asks for enough for 95% of them. For the 369 validators that was 30% to 90% of the ETH's value, 37% on average.

### How the simulation is built

Two plugins (`ISimulationModule`) add what a staking exit needs. They can move money but not trade, and the strategy can trade but not move money.

- **Payout lock.** Takes the 32 ETH out of the wallet when the exit is accepted and gives them back in the minute of the real payout, read from Ethereum's blocks. Until then the ETH can't be sold. Small reward payments don't count as the payout.
- **Transfer desk.** Moves money between the wallet and the exchanges. A transfer takes two hours and costs 1 USDT. Money on its way has an account of its own, so nothing disappears in between.

Each validator's ETH is booked into the wallet as a purchase at the promised price. So the account changes by exactly the difference between what was delivered and what was promised, and Bytex's drawdown shows how well the promises were kept on the way.

## Run it

You need the .NET 10 SDK. Run everything from the root of the repository. The commands are the same in Bash and PowerShell, and no account or API key is needed.

**Build**

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release
```

**A quick look, without any download.** Made-up prices and validators, seed 2030, four owners:

```sh
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- sample
dotnet run --project src/Bytex.Cli -c Release --no-build -- --plugins examples/community/mithileshofficial06-exit-pilot/src/ExitPilot/bin/Release/net10.0 backtest --config data/exit-pilot/sample/backtest.json --output ./reports
```

**The main run.** The first command downloads 18 files (24 MB) from Binance's public archive and compares each one with its checksum. The last one recalculates all receipts from Bytex's own files and compares the result with `result.json`:

```sh
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- download
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- load
dotnet run --project src/Bytex.Cli -c Release --no-build -- --plugins examples/community/mithileshofficial06-exit-pilot/src/ExitPilot/bin/Release/net10.0 backtest --config examples/community/mithileshofficial06-exit-pilot/backtest.json --output ./reports
dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build -- check --same-as examples/community/mithileshofficial06-exit-pilot/result.json
```

**Everything else** starts with the same `dotnet run ... --` as the download:

| Command | What it does |
|---|---|
| `config day --day 2025-10-27` | Writes the configuration for one owner. Run it with `backtest --config data/exit-pilot/day-2025-10-27.json` |
| `config failure` | The main run with a failing exchange. `--kind WithdrawalsPaused` and `--kind WithdrawalMissing` fail in other ways |
| `check --config <file>` | Checks the receipts of any of these runs |
| `pick --validators 1,2,3 --now <time> --unlock <time>` | Says which of your validators should be paid first, and when |
| `cash --day 2025-07-25` | The cash guide (first `download --set guide`) |
| `study` | The 369 validators, about four minutes (first the sets `main`, `guide` and `study`, 180 MB in all) |
| `payout-days` | The test of the expected payout day |
| `worst-funding` | The most expensive 31 days of funding since 2021 |
| `promises` | Ten promises that are still open, see below |
| `chain exits`, `chain line`, `chain payments` | Read the lists again from public Ethereum data |
| `charts` | Draws the charts on this page |

The tests: `dotnet test examples/community/mithileshofficial06-exit-pilot/tests/ExitPilot.Tests -c Release`

## Results

### The main run: 100 validators, one wallet

`backtest.json` covers the longest queue so far. On each day from 25 July to 1 November 2025 it takes the first block with the most exits, which always has 16, and treats the 16 as one owner who takes out one validator. The rule picks it. Up to 50 validators wait at the same time.

![Account value with and without ExitPilot](charts/account.svg)

Figures to check in `result.json` and `summary.txt`, all in USDT:

| | |
|---|---|
| Account value | 20,000,000.00 at the start, 20,016,777.80 at the end |
| Largest drawdown | 107,890.60 (0.54%) |
| Fees | 43,851.78, of which 13,432.57 are given back because the booked purchases don't really happen |
| Orders and fills | 836 and 833 |
| Period | 24 July 2025, 21:00 to 20 December 2025, 00:00 UTC |

The wallet holds 5,820,000 USDT of cash for the shorts. That is what the cash guide says for 100 validators on the first day (49.4% of the ETH). The other 14,180,000 USDT only pay for the booked purchases.

| | With ExitPilot | Without |
|---|---|---|
| Promised, all 100 together | 13,432,569.60 | 13,432,569.60 |
| Delivered, all 100 together | 13,449,347.40 (+0.12%) | 12,135,815.26 (-9.7%) |
| Within 1% of the promise | 100 of 100 | 5 of 100 |
| Lowest and highest result | -0.45% and +0.56% | -41.0% and +33.8% |

At most 1,411,360 USDT of the cash was in use at one time, and 417 transfers were made. 96 of the 100 payouts came within a day of the expected time, 98 within the margin. The other two came about a week early.

Two notes on Bytex's summary: the ETH line shows a drawdown of 1,600 ETH, which is the ETH in the queue (50 x 32), and the "positions" are the four netted markets, so win rate and expectancy say nothing here.

### One receipt

Validator 1321833, picked from the 16 of 27 October 2025. The numbers are from the main run.

| | USDT |
|---|---|
| **Promised:** 32 ETH at 4,162.42 | **133,197.44** |
| ETH sold on 11 December 2025 | 102,264.00 |
| Gain of the short | 31,035.20 |
| Funding received | 626.87 |
| Trading fees (102.26 for the ETH, 258.78 for the short) | -361.04 |
| Its share of the transfers | -5.02 |
| **Delivered** | **133,560.00** |
| Difference | +362.56 (+0.27%) |
| Without protection | 102,161.74 (-23.3%) |

It expected the payout on 10 December, give or take three days, and it came on 11 December, 11:35 UTC. `results/receipts.csv` has all 100.

### An exchange fails

The same run, but EXCHANGE2 fails during the crash of 10 October 2025. The price reached its low at 21:20 UTC.

| | Lost, shared by the receipts | Account value at the end | Protected to the end |
|---|---|---|---|
| No answer, or withdrawals paused, from 21:10 | 486,906 (3.6% of all promises) | 19,530,084.11 | 100 of 100 |
| A withdrawal goes missing from 21:10 | 508,748 (3.8%) | 19,508,323.50 | 100 of 100 |
| No answer from 21:21, right after the low | 626,418 (4.7%) | 19,391,174.29 | 100 of 100 |

The lower the price, the more a short has gained, and the more money is on the exchange when it fails. The other two exchanges take over in the next minute. The loss is shared by the validators that had a short there at that moment. The last row is `config failure --at 2025-10-10T21:21:00Z`.

### The full study: 369 validators, one after the other

The first exit of every Monday and every Thursday from 22 May 2023 to 30 November 2026. Each validator has its own wallet with only the cash that the guide asked for on that day. The Thursdays were not looked at while the rules were made.

| | Within 1% | Protected to the end | Lowest and highest |
|---|---|---|---|
| Cash of the guide | 361 (98%) | 361 | -6.0% and +13.6% |
| 36.5% cash for everybody | 363 | 362 | -5.6% and +7.6% |
| Enough cash | 367 | 369 | -0.6% and +1.7% |
| No protection | 54 (15%) | | -38.9% and +41.8% |

A flat share of cash did as well as the guide. The guide tells you how much a wait needs. It doesn't give better results.

**The eight that lost their protection.** All of them waited while ETH rose fast. The short used up the cash, was closed, and from then on the owner had the market price again:

| Exit | Validator | Protection ended | Result | Without protection | With enough cash |
|---|---|---|---|---|---|
| 13 May 2024 | 142062 | 20 May 2024 | +5.0% | +27.6% | +1.7% |
| 20 May 2024 | 1244011 | 23 May 2024 | -6.0% | +22.3% | 0.0% |
| 1 May 2025 | 458983 | 9 May 2025 | +9.1% | +37.0% | -0.2% |
| 5 May 2025 | 842022 | 9 May 2025 | +13.6% | +41.8% | -0.1% |
| 8 May 2025 | 273071 | 9 May 2025 | +1.7% | +29.5% | -0.1% |
| 10 July 2025 | 1586220 | 18 July 2025 | +5.5% | +34.1% | +0.1% |
| 14 July 2025 | 1816008 | 20 July 2025 | -2.3% | +26.0% | +0.1% |
| 17 August 2026 | 1230588 | 21 August 2026 | +0.3% | +28.3% | -0.2% |

The worst receipt of all, validator 1244011: promised 98,374.40, ETH sold for 120,479.68, loss of the short 27,868.48, funding 122.65, fees 232.75, transfers 9.00, delivered 92,492.10 USDT.

`results/study-369.csv` has one line for each validator. Binance had not published the funding rates of December 2026 yet, so the last two of the 369 (exits of 26 and 30 November) are calculated without their last four and three funding payments.

### Ten open promises

Ten owners asked to leave between 12 and 21 December 2026. Their ETH unlocks between 8 and 15 January 2027, after this entry was finished. `results/open-promises.csv` names the validator, the price and the expected day for each. When they have been paid, anyone can finish them:

1. `chain line --to <newest block> --output data/exit-pilot/line.csv`
2. `chain payments --exits examples/community/mithileshofficial06-exit-pilot/lists/exits-open.csv --line data/exit-pilot/line.csv --output data/exit-pilot/open.csv`
3. `promises --payments data/exit-pilot/open.csv`

Binance publishes the funding rates of a month when the month is over, so the receipts are complete from February on.

## Ten tests

Nine run with `dotnet test`, on small made-up markets or on the lists of this entry. The last one uses real prices.

| Test | Expected | Result |
|---|---|---|
| A small reward arrives before the payout | The short stays open | Passed |
| The payout comes one round late | The short stays open until then | Passed |
| The cash runs out, then the price crashes | The short closes once, and the receipt says that the protection ended | Passed |
| An exchange fails, in three ways | The others take over its part, and the receipts explain every cent | Passed |
| 20 exits on one day | 20 receipts, and the short equals the waiting ETH | Passed |
| The same payout is listed twice | It counts once | Passed |
| The payout is moved to a later day | Every order before the first date is identical | Passed |
| Orders are filled in part or not at all | The short follows the ETH that was really sold, and the rest is sent again | Passed |
| Everything after the exit is cut off or replaced | Pick and expected day stay the same | Passed |
| The most expensive funding since 2021: 31 days from 27 August 2022, with a made-up validator | The receipt shows the cost | Funding -1.85%, result -2.32%, without protection -11.1% |

## Assumptions and limits

- **It needs cash.** For a wait of about 20 days the guide asks for 43% of the ETH's value. If ETH rises faster than in 95% of earlier waits, the protection can end early.
- **An exchange can fail.** Then its share of the money is gone.
- **Prices.** The wallet uses Binance's spot prices, and all three exchanges use Binance's perpetual prices and funding rates. Real exchanges differ a little.
- **Fills.** Orders fill at the opening price of the next candle. On the exchanges an order gets at most 10% of the candle's volume, and the rest is sent again. The sale of 32 ETH fills in one piece.
- **Fees.** 0.1% for the ETH sale, 0.05% each time a short opens or closes.
- **Exchanges only pay out realised gains.** So a part of the short is bought back and sold again before a gain can leave.
- **The owners.** Nobody can see from outside who belongs together. On 38 of the 100 days the 16 validators had the same payout address. On the others they are treated as if they had.
- **Less than 32 ETH.** A few validators were penalised and got a little less back. The receipt shows the difference as a loss.

**What did not work.** These ideas were tested on the same data, outside Bytex, and dropped:

- Covering only as much ETH as the cash can carry: fewer shorts were cut off, but the average distance from the promise grew.
- Letting the short go at a fixed price and coming back later: the worst result went from -16.7% to -29.8%.
- Earning money while waiting, by buying staked ETH at a discount: the discount was 0.5% or more on only 19 days in 3.6 years.
- A smarter cash rule: a flat share did just as well.

## Data

| Data | Source | In this folder |
|---|---|---|
| ETH/USDT candles and funding rates | [Binance public data](https://github.com/binance/binance-public-data), CC BY-NC-SA 4.0 | Not included. `lists/downloads.csv` has the address and SHA-256 checksum of each file |
| Exits | [Xatu by ethPandaOps](https://github.com/ethpandaops/xatu-data), CC BY 4.0 | `exits.csv` (1,600), `exits-341-days.csv` (5,393), `exits-369.csv`, `exits-open.csv` (160) |
| Payments and payout line | Ethereum's blocks, from public nodes | `payments.csv`, `payments-369.csv`, `payout-line.csv` (10,851 readings, one every three hours since April 2023) |
| Length of the exit queue | [validatorqueue.com](https://www.validatorqueue.com), its [history](https://github.com/etheralpha/validatorqueue-com) is under the MIT licence | `queue-waits.csv` |

Built and run with Bytex 1.0.1, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. The runs use no random numbers. Only the made-up sample does, and its seed is fixed.

This entry was made with the help of an AI assistant (Claude), for research, code, tests and text. The numbers on this page come from the commands above.
