# ExitPilot: details

The [README](README.md) has the idea, the rules, the main results and the commands to repeat them. This page has the rest.

## How the simulation is built

Two plugins (`ISimulationModule`) add what a staking exit needs. They can move money but not trade, and the strategy can trade but not move money.

- **Payout lock.** Takes the 32 ETH out of the wallet when the exit is accepted and gives them back in the minute of the real payout, read from Ethereum's blocks. Until then the ETH can't be sold. Small reward payments don't count as the payout.
- **Transfer desk.** Moves money between the wallet and the exchanges. A transfer takes two hours and costs 1 USDT. Money on its way has an account of its own, so nothing disappears in between.

Each validator's ETH is booked into the wallet as a purchase at the promised price. So the account changes by exactly the difference between what was delivered and what was promised, and Bytex's drawdown shows how well the promises were kept on the way.

## The pick and the cash in detail

**The expected day.** The next round takes as long as the last one, plus the difference between the last round and the average of the last six, divided by 2.5. The margin is one day if the ETH unlocks within 20 days, and three days otherwise. A validator that was never paid counts as coming right after the highest number reached so far.

**The six hours.** A turn less than six hours after the unlock isn't picked, because it may just be missed. In the groups of 6 and 7 December 2026, some validators had been expected two to three hours after their unlock, missed their turn and were paid five days later. The rule had picked others.

**The cash.** The guide looks at every wait of the same length since January 2021 that had already ended, and asks for enough for 95% of them. If the wallet can't pay the deposits, there is no promise.

**How good is the expected day?** `payout-days` compares it with three simpler forecasts. All of them only use what was known at the exit, except the last one, which even knows the middle delay of all these validators. Paid within a day of the forecast:

| | 5,393 validators on 341 other days | Of these, unlock more than 20 days away (176, on 11 days) | 1,600 validators on the 100 days of the main run |
|---|---|---|---|
| **ExitPilot** | 97.7% | 46.6% | 92.3% |
| The last round again, without the change | 99.5% | 100% | 55.4% |
| Unlock plus half a round | 26.3% | 22.7% | 23.4% |
| Unlock plus the middle delay | 27.2% | 20.5% | 20.9% |

So reading the line is what counts. The change of the round length helped a lot on the days of the main run, but those days were used to make the rule. On the other days it did a little harm, and on the long waits among them a lot. 97.7% of these were still paid within the margin of three days. The rule stays as it is, because it was fixed before the first run in Bytex and the open predictions were made with it.

**What the pick adds.** In the main run, the picked validator was paid 1.3 days sooner than the average of its 16, and 2.7 days sooner on the 50 days on which the choice made a difference (the first of the 16 was more than half a day ahead of the average). On the 341 other days, with shorter waits, it was 0.5 days, and 1.4 days on the 112 days with a difference.

## All commands

They start with `dotnet run --project examples/community/mithileshofficial06-exit-pilot/tools/ExitPilot.Tools -c Release --no-build --`.

| Command | What it does |
|---|---|
| `config day --day 2025-10-27` | Writes the configuration for one owner. Run it with `backtest --config data/exit-pilot/day-2025-10-27.json` |
| `config failure` | The main run with a failing exchange. `--kind WithdrawalsPaused` and `--kind WithdrawalMissing` fail in other ways |
| `check --config <file>` | Checks the receipts of any of these runs |
| `pick --validators 1,2,3 --now <time> --unlock <time>` | Says which of your validators should be paid first, and when |
| `cash --day 2025-07-25` | The cash guide (first `download --set guide`) |
| `study` | The 369 validators, about five minutes (first the sets `main`, `guide` and `study`, 180 MB in all) |
| `payout-days` | The test of the expected payout day, next to simpler forecasts. With `--exits examples/community/mithileshofficial06-exit-pilot/lists/exits.csv`, the same for the days of the main run |
| `plain` | ExitPilot against a plain short on one exchange, about twelve minutes (only the set `main`) |
| `worst-funding` | The most expensive 31 days of funding since 2021 |
| `promises` | The twelve open predictions, see below |
| `forecast` | The expected payout of all 192 validators in these groups |
| `chain line --update --output <file>` | Adds the newest readings to the payout line, in a few seconds. `pick --line <file>` then works for an exit of today |
| `chain exits`, `chain line`, `chain payments` | Read the lists again from public Ethereum data |
| `charts` | Draws the charts of the README |

The groups of 2 to 7 December 2026: `chain exits --from 2026-12-02 --days 6 --output data/exit-pilot/december.csv`, then `forecast --exits data/exit-pilot/december.csv`.

A small example without any download, four owners with made-up prices, seed 2030: `sample`, then `backtest --config data/exit-pilot/sample/backtest.json` with the same `--plugins` and `--output` as in the README.

The tests: `dotnet test examples/community/mithileshofficial06-exit-pilot/tests/ExitPilot.Tests -c Release`

## More about the main run

The wallet holds 5,820,000 USDT of cash for the shorts. That is what the cash guide says for 100 validators on the first day (49.4% of the ETH). The other 14,180,000 USDT only pay for the booked purchases.

At most 1,411,360 USDT of the cash was in use at one time, and 417 transfers were made. 96 of the 100 payouts came within a day of the expected time, 98 within the margin. The other two came about a week early.

Two notes on Bytex's summary: the ETH line shows a drawdown of 1,600 ETH, which is the ETH in the queue (50 x 32), and the "positions" are the four netted markets, so win rate and expectancy say nothing here.

### The receipt of validator 1321833 in full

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

## An exchange fails: all runs

The main run, but EXCHANGE2 fails during the crash of 10 October 2025. The price reached its low at 21:20 UTC.

| | Lost, shared by the receipts | Account value at the end | Protected to the end |
|---|---|---|---|
| No answer, or withdrawals paused, from 21:10 | 486,906 (3.6% of all promises) | 19,530,084.11 | 100 of 100 |
| A withdrawal goes missing from 21:10 | 508,748 (3.8%) | 19,508,323.50 | 100 of 100 |
| No answer from 21:21, right after the low | 626,418 (4.7%) | 19,391,174.29 | 100 of 100 |

In the last case, 70 of the 100 stay within 1% of their promise. The other 30 share the loss and end between -16.6% and -13.6%.

The lower the price, the more a short has gained, and the more money is on the exchange when it fails. The other two exchanges take over in the next minute. The loss is shared by the validators that had a short there at that moment. The last row is `config failure --at 2025-10-10T21:21:00Z`.

## ExitPilot and a plain short

`plain` runs the 100 days of the main run again, once with ExitPilot and once with a plain short. Both get 49.4% cash, and each validator has its own wallet, so nobody pays for somebody else. The plain short takes the first validator of the block, sends all its cash to one exchange, opens an equal short and does nothing until the ETH has arrived.

| | Within 1% | Lowest and highest | Protected to the end | Average wait | Lost on the exchange |
|---|---|---|---|---|---|
| ExitPilot | 100 of 100 | -0.5% and +0.5% | 100 | 31.7 days | |
| Plain short | 100 of 100 | -0.4% and +0.6% | 100 | 32.7 days | |
| ExitPilot, an exchange fails | 0 of 30 | -16.4% and -11.2% | 30 | 44.7 days | 548,256 (13.0%) |
| Plain short, its exchange fails | 0 of 30 | -91.5% and -59.8% | 0 | 45.7 days | 2,977,831 (70.7%) |

The exchange stops answering on 10 October 2025 at 21:21 UTC. The last two rows are the 30 validators that were waiting at that moment. Percentages are shares of what they were promised. Without a failure the plain short even ends slightly higher (+0.2% instead of +0.1%), mostly because it pays fewer fees. Somebody who keeps most of the cash at home, spreads the rest over three exchanges and looks after it every hour does by hand what ExitPilot does.

For the plain short, the payout is the moment at which the payout line reached the validator, with 32 ETH. `results/plain-short.csv` has all 260 receipts.

## The study of 369 validators

The Thursdays were not looked at while the rules were made.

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

## The open predictions

`results/open-promises.csv` names the validator, the price and the expected day for each of the twelve. Their ETH unlocks between 3 and 15 January 2027. When they have been paid, anyone can check them:

1. `chain line --update --output data/exit-pilot/line.csv` adds the payout line up to now.
2. `forecast --line data/exit-pilot/line.csv` compares the expected time of all 192 validators with the real one.
3. `chain payments --exits examples/community/mithileshofficial06-exit-pilot/lists/exits-open.csv --line data/exit-pilot/line.csv --output data/exit-pilot/open.csv`
4. `promises --payments data/exit-pilot/open.csv` writes the receipts of those that have been paid.

Binance publishes the funding rates of a month when the month is over, so the receipts are complete from February on.

## Ten tests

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

## Further assumptions

- **Fills.** Orders fill at the opening price of the next candle. On the exchanges an order gets at most 10% of the candle's volume, and the rest is sent again. The sale of 32 ETH fills in one piece.
- **Fees.** 0.1% for the ETH sale, 0.05% each time a short opens or closes, 1 USDT for each transfer.
- **Exchanges only pay out realised gains.** So a part of the short is bought back and sold again before a gain can leave.
- **Less than 32 ETH.** A few validators were penalised and got a little less back. The receipt shows the difference as a loss.

## Where the data comes from

| Data | Source | In this folder |
|---|---|---|
| ETH/USDT candles and funding rates | [Binance public data](https://github.com/binance/binance-public-data), CC BY-NC-SA 4.0 | Not included. `lists/downloads.csv` has the address and SHA-256 checksum of each file |
| Exits | [Xatu by ethPandaOps](https://github.com/ethpandaops/xatu-data), CC BY 4.0 | `lists/exits*.csv` |
| Payments and payout line | Ethereum's blocks, from public nodes | `lists/payments*.csv`, `lists/payout-line.csv` |
| Length of the exit queue | [validatorqueue.com](https://www.validatorqueue.com), its [history](https://github.com/etheralpha/validatorqueue-com) is under the MIT licence | `lists/queue-waits.csv` |

## What did not work

These ideas were tested on the same data, outside Bytex, and dropped:

- Covering only as much ETH as the cash can carry: fewer shorts were cut off, but the average distance from the promise grew.
- Letting the short go at a fixed price and coming back later: the worst result went from -16.7% to -29.8%.
- Earning money while waiting, by buying staked ETH at a discount: the discount was 0.5% or more on only 19 days in 3.6 years.
- A smarter cash rule: a flat share did just as well.

And one that is still in the rule: the change of the round length, see "How good is the expected day?" above.
