# Poker regret

**Result: the entry FAILS. The promise about regret held on every span, but the drawdown was 51 % against a limit of 30 %,
and from 2022 the account lost money.** Rules and pass marks were published in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-poker-regret)
before any market data was read for this rule.

The programs that solved a form of two-player poker learn with one habit. After every hand they ask how much better off
they would be if they had always played the other move. That number is the *regret* for the move. They then play each move
in proportion to its regret, and a regret that would fall below zero is set back to zero.

This strategy plays the market the same way. It has three moves a day: hold cash, hold BTC, hold ETH. At every UTC
midnight it adds up what it wishes it had held, and then holds that, in proportion. The signal has no settings: no
look-back, no threshold, no learning speed. The only numbers a person chose are the safety limits around it.

`BTCUSDT` and `ETHUSDT` spot, 1 hour candles, one decision a day, long only, cash account, no leverage.

## A promise that can be checked

The rule comes with a proof that does not care what prices do. Take any start day and any end day, chosen afterwards with
full hindsight:

> What BTC (or ETH, or cash) made between those days, minus what the rule made, is never more than the growth of that
> move's regret counter between them. No counter is ever above the square root of all squared daily regrets so far.

`promise` in the tool tests that on the log of a run: every start day, every end day, every move. It redoes the
arithmetic itself and shares none of it with the strategy. One failure would mean the code is wrong.

**What it is not.** It is not a promise of profit. It is about daily returns added up, not compounded, before fees, for
the rule's own book at full stake. The account holds at most 60 % of that and has stops. The gap between the two is
printed by `check`.

## Rules

| Part | Rule |
| --- | --- |
| Day | ends with the candle stamped 00:00 UTC, once both coins have delivered it. If one is missing, its last close is used |
| Score | each move's return that day, minus what the held shares made, is added to that move's counter. A counter below zero becomes zero |
| Shares | each counter divided by the sum of the three. All zero means cash |
| Size | 60 % of equity x the coin's share. At least 40 % is always cash |
| Band | a gap below 5 % of equity is left alone, except when the target is nothing |
| Orders | at the next open. A purchase counts only on cash that is there now |

### A worked example

| Day | Return of cash, BTC, ETH | Shares held | The rule made | Counters after | Shares for the next day |
| --- | --- | --- | ---: | --- | --- |
| 1 | 0, 10 %, 5 % | 1, 0, 0 | 0 % | 0, 0.10, 0.05 | 0, 2/3, 1/3 |
| 2 | 0, -6 %, 3 % | 0, 2/3, 1/3 | -3 % | 0.03, 0.07, 0.11 | 1/7, 1/3, 11/21 |

## Risk

| Limit | Setting | Default |
| --- | --- | --- |
| Most in coins | `maxInvested` | 0.60 of equity |
| Stop, for each coin | `stopFraction` | 15 % under its last daily close, resting at the venue from the fill on, moved each day |
| After a stop | `coolOffDays` | that coin is not bought at the next 3 daily closes. Its counter still runs |
| Account brake | `brakeDrawdown`, `brakeDays` | 25 % under the best daily close: everything sold, 30 days in cash, then the best is counted again |

- The stop measures one bad day, not the whole trade. It moves down as well as up.
- Every sale is reduce-only, so none can open a short position.
- A gap below a stop fills at the gap. The brake is looked at once a day, so a fall can pass 25 % before it acts.
- While a sale waits for the next open, the stop covers only the coins that stay.

## Why it could work

Coins have had long rises and long falls. The rule leans into what has been paying and lets go once holding it starts to
be regretted. How quickly it lets go depends on how much it earned first, so a long rise earns more patience than a short
one. Setting counters back to zero lets it forget: a coin that was hopeless for a year can come back within days. It
should lose in a market that swings without going anywhere, because there it always arrives late.

## Pass marks

Written down before any market data was looked at for this rule, and not changed since.

Same code, stops, brake, band and fees for all controls, one setting changed:

- `noClip`: the older rule, where a counter may go below zero. It isolates the step the poker programs added.
- `constantMix`: the same average share of each coin as the submitted run held, every day. It isolates the timing. Its two
  weights can only be read from the submitted run, so that file is completed afterwards.
- `trend90`: 30 % of equity in a coin that is above its close 90 days ago.
- `buyAndHold`: 30 % of equity in each coin, bought once.

| Mark | Passes when | Result |
| --- | --- | --- |
| 1. The promise | no failure over every pair of days and every move, tolerance 1e-9. A failure voids the run | met: 0 failures in 15,897,420 spans |
| 2. The timing | return divided by maximum drawdown is above `constantMix`, full period | met: 2.754 against 2.499 |
| 3. In both halves | the same in 2018 to 2021 and in 2022 to 2026, each alone | **not met**: 3.786 against 2.185, then -0.274 against 0.214 |
| 4. Drawdown | at most 30 % | **not met**: 51.06 % |
| 5. Fees | at most 1.5 % of average equity a year | met: 0.361 % |
| 6. The clip | return divided by maximum drawdown is above `noClip`. If not, the poker step added nothing | met: 2.754 against 1.510 |

Marks 1 to 5 are needed to call it a success. In marks 2, 3 and 6 a run that lost money passes nothing.

## Results

Binance hourly candles, January 2018 to November 2026, 100,000 USDT to start, 0.1 % fee per fill.

| | regret | noClip | constantMix | trend90 | buyAndHold |
| --- | --- | --- | --- | --- | --- |
| Return | 140.62 % | 84.31 % | 125.92 % | 286.24 % | 208.78 % |
| Maximum drawdown | 51.06 % | 55.84 % | 50.38 % | 40.49 % | 66.73 % |
| Return / drawdown, full period | 2.754 | 1.510 | 2.499 | 7.069 | 3.129 |
| Return / drawdown, to 2021 | 3.786 | 2.269 | 2.185 | 5.333 | 2.408 |
| Return / drawdown, from 2022 | -0.274 | -0.309 | 0.214 | 0.978 | 0.378 |
| Fees, % of average equity a year | 0.361 | 0.407 | 0.315 | 0.784 | 0.378 |
| Average share in BTC | 11.9 % | 14.4 % | 11.2 % | 15.6 % | 28.5 % |
| Average share in ETH | 30.4 % | 30.1 % | 26.6 % | 14.5 % | 26.9 % |

Largest regret over any span: 1.9909, under the bound of 2.2761. Daily returns added up over the period: the rule 3.2506,
cash 0, BTC 3.3397, ETH 3.9916.

The rule's own book at 60 % of equity made 293.35 %. The account made 140.62 %, after fees of 7.07 % of the starting cash.
The rest of the gap is the band, the stops, the cool-off and the brake.

| Year | Return % | Max drawdown % | Fills | Fees USDT |
| --- | ---: | ---: | ---: | ---: |
| 2018 | -36.32 | 47.49 | 66 | 742.51 |
| 2019 | 10.20 | 32.49 | 21 | 358.69 |
| 2020 | 110.82 | 26.20 | 18 | 406.41 |
| 2021 | 89.13 | 29.95 | 39 | 2244.52 |
| 2022 | -23.58 | 31.33 | 8 | 595.73 |
| 2023 | 35.56 | 13.58 | 3 | 40.23 |
| 2024 | 28.64 | 29.63 | 6 | 344.18 |
| 2025 | -8.46 | 30.70 | 17 | 1699.51 |
| 2026 | -29.50 | 35.86 | 8 | 637.12 |

The full output is in `evidence/results/`.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
# the strategy, as a plugin
dotnet build examples/community/sireadell-poker-regret/strategy -c Release -o ./data/poker-regret/plugins/poker-regret

# the tests. They need no data
dotnet test examples/community/sireadell-poker-regret/tests -c Release

# the data: Binance's public archive, no account. Every file is checked against Binance's own SHA-256
dotnet run --project examples/community/sireadell-poker-regret/tool -c Release -- binance --symbol BTCUSDT --out ./data/poker-regret/binance --catalog ./data/poker-regret/catalog
dotnet run --project examples/community/sireadell-poker-regret/tool -c Release -- binance --symbol ETHUSDT --out ./data/poker-regret/binance --catalog ./data/poker-regret/catalog

# the submitted run. Its log is kept, because the ledger is in it
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/poker-regret/plugins backtest --config examples/community/sireadell-poker-regret/backtest.json --output ./reports > data/poker-regret/run.log

# mark 1, and a replay of the run from its fills alone
dotnet run --project examples/community/sireadell-poker-regret/tool -c Release -- promise --log data/poker-regret/run.log --catalog ./data/poker-regret/catalog
dotnet run --project examples/community/sireadell-poker-regret/tool -c Release -- check --result reports/sireadell-poker-regret/result.json --catalog ./data/poker-regret/catalog --log data/poker-regret/run.log
```

`check` prints `mixBtc` and `mixEth`, the average shares of the run. They belong in `evidence/constant-mix.json`. While
both are 0 that control refuses to start. Then the controls and marks 2 to 6:

```sh
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/poker-regret/plugins backtest --config examples/community/sireadell-poker-regret/evidence/constant-mix.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/poker-regret/plugins backtest --config examples/community/sireadell-poker-regret/evidence/no-clip.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/poker-regret/plugins backtest --config examples/community/sireadell-poker-regret/evidence/trend90.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/poker-regret/plugins backtest --config examples/community/sireadell-poker-regret/evidence/buy-and-hold.json
dotnet run --project examples/community/sireadell-poker-regret/tool -c Release -- marks --catalog ./data/poker-regret/catalog --regret reports/sireadell-poker-regret/result.json --constant-mix data/poker-regret/reports/poker-constant-mix/result.json --no-clip data/poker-regret/reports/poker-no-clip/result.json --trend90 data/poker-regret/reports/poker-trend90/result.json --buy-and-hold data/poker-regret/reports/poker-buy-and-hold/result.json
```

Without a network connection, `sample` writes made-up candles for both coins. They show that the package works and say
nothing about markets.

```sh
dotnet run --project examples/community/sireadell-poker-regret/tool -c Release -- sample --catalog ./data/poker-regret/sample --days 900
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/poker-regret/plugins backtest --config examples/community/sireadell-poker-regret/evidence/offline.json > data/poker-regret/offline.log
dotnet run --project examples/community/sireadell-poker-regret/tool -c Release -- promise --log data/poker-regret/offline.log --catalog ./data/poker-regret/sample
```

## Why the promise holds

The shares are proportional to the counters, so the counters multiplied by the day's regrets add up to zero. Squaring
"counters plus today's regrets" therefore gives the old squares plus today's squares and nothing else, and setting a
negative counter to zero can only make that smaller. So the squared counters never add up to more than all squared daily
regrets so far. And because setting a counter to zero only ever raises it, a counter grows by at least the regret of the
day. Added over any span, that is the first statement. When all counters are zero, any shares would do; cash is used.

The first statement holds for `noClip` too. The bound in this simple form is the one of the clipped rule.

## Limits

- After years of data it behaves much like a slow trend follower. What is new is how it gets there and what can be proved
  about it, not a new source of profit.
- The bound can be loose. It is printed beside what the coins themselves made, so a reader can judge what it is worth.
- BTC and ETH were chosen today, knowing that both survived. We have used hourly BTCUSDT from 2018 in other work.
- The stops and the brake are outside the proof. When they act, the account and the rule's book part ways.
- The backtest charges 0.1 % per fill and no spread. An order gets at most a tenth of a candle's volume.
- The strategy keeps its own count of the coins it bought. It expects an account that starts with none.

## Nearest entries

| Entry | What it does | How this differs |
| --- | --- | --- |
| #3761, #528 | rank coins on a fixed look-back and hold the leaders | no look-back and no ranking. Shares follow what the strategy itself missed |
| #3083 | rotates BTC, ETH and SOL on momentum | the same goal, without a bound that can be checked |
| #3758, #3882 | fixed rules vote on exposure | there the votes do not learn from their own record. Here the record is the signal |
| #3747 | tests its own profit per trade and stops for good if it fails | that decides whether to go on. This decides what to hold |

## References

- S. Hart and A. Mas-Colell (2000), "A simple adaptive procedure leading to correlated equilibrium", *Econometrica*
  68(5), 1127-1150. Shares in proportion to regret.
- O. Tammelin, N. Burch, M. Johanson and M. Bowling (2015), "Solving heads-up limit Texas hold'em", *IJCAI*, 645-651. The
  clip at zero, and a proof of what it adds.
- M. Bowling, N. Burch, M. Johanson and O. Tammelin (2015), "Heads-up limit hold'em poker is solved", *Science* 347(6218),
  145-149.

## Files

| Path | What it is |
| --- | --- |
| `strategy/RegretBook.cs` | the signal |
| `strategy/DayClock.cs`, `HoldingPlan.cs`, `SafetyRule.cs` | the day ends, the targets of the rule and its controls, the cool-off and the brake |
| `strategy/PokerRegretStrategy.cs` | the orders |
| `tests/` | the worked example, the promise on generated markets, backtests through the Engine, the measuring code |
| `tool/` | the importer, the made-up candles, the checker of the promise, the replay and the pass marks |
| `backtest.json` | the submitted run |
| `evidence/` | the configurations of the controls and of the offline run |
| `CHANGES.md` | where the build differs from the first design, and why |
