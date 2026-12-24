# Shuffle test

Market: `BTC/USDT` spot, long only, cash account (no leverage). Candles: 4 hours. C# strategy, loaded with `--plugins`.

A week in which the price rose can be a steady climb or a lucky jumble. This strategy tells them apart by asking the
week itself. It takes the week's 42 moves, shuffles them into 999 random orders, and measures the worst fall from a
high in each. All of those orders end at the same price. **It buys only when at most 5 % of them had as small a worst
fall as the order that really happened.**

The same 999 orders also give the stop. They show how far the price could have dropped on the way with nothing changed
but the order of the moves, so the stop sits where 95 % of them would not have reached, and the position is sized so
that hitting it costs 1 % of equity.

## Results

Every setting, control and pass mark on this page was written down before the strategy was run on any market. The
rules, code, controls and marks were published before the first market run, on 24 December 2026, in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-shuffle-test).
Since then only this page and the output files have changed.

| Mark | Wanted | Found |
| --- | --- | --- |
| 1. False passes on generated candles whose order means nothing | 4 % to 6 % | **PASS**: 4.65 % |
| 2. Closed trades, BTCUSDT 2020 to 2025 | at least 40; fewer means "cannot tell" | **PASS**: 66 |
| 3. Average trade after fees, in units of its own starting risk | above 0 | **PASS**: 0.4637 |
| 4. That average against the controls | above `off`, and above at least 19 of 20 placebo runs | **PASS**: `off` 0.1013; 20 of 20 placebos beaten (the best of them 0.3021) |
| 5. Marks 3 and 4 (against `off`) in 2020 to 2022 and in 2023 to 2025, each alone | both halves | **PASS**: 0.4752 against 0.0855 for `off`, then 0.4535 against 0.1164 |
| 6. Largest fall of equity | under 15 % | **PASS**: 5.36 % |

Verdict: all six marks are met on BTCUSDT. The same settings on ETHUSDT miss marks 4 and 5, shown below, so this is a result on one market and not a general one.

All six are needed. The marks are not moved after a run. If a setting is ever changed after the first market run, this
page will show both runs.

BTCUSDT, 100,000 USDT to start, 0.1 % fee per fill:

| Run | Return | Largest fall | Closed trades | Average trade (starting risk = 1) |
| --- | ---: | ---: | ---: | ---: |
| **Shuffle test (submitted)** | +34.18 % | 5.36 % | 66 | **0.4637** |
| `off`: every week that rose | +31.46 % | 10.86 % | 295 | 0.1013 |
| `placebo`: middle of 20 seeds | +19.91 % | 7.36 % | 136 | 0.1464 |
| Buy and hold at the strategy's average exposure | +27.62 % | 14.97 % | none | none |

ETHUSDT with the same frozen settings, reported whatever it shows and not part of the marks: it makes money and does **not** beat its controls.

| Run | Return | Largest fall | Closed trades | Average trade (starting risk = 1) |
| --- | ---: | ---: | ---: | ---: |
| **Shuffle test (same settings)** | +14.68 % | 9.55 % | 68 | 0.2086 |
| `off`: every week that rose | +50.41 % | 10.33 % | 284 | 0.1496 |
| `placebo`: middle of 20 seeds | +27.74 % | 7.14 % | 144 | 0.1774 |
| Buy and hold at the strategy's average exposure | +41.71 % | 34.09 % | none | none |

Read as marks, ETHUSDT meets 2, 3 and 6. It misses 4 (it beats `off` and only 14 of 20 placebos) and 5 (from 2023 the
average trade is 0.0317 against 0.1360 for `off`).

**How to read this.** The marks are about the quality of each trade, not the total profit. The test skips most weeks, holds
coin for a small part of the time (2.5 % average exposure on BTCUSDT, 1.9 % on ETHUSDT) and earns modest totals: on
BTCUSDT 2 of the 20 placebos ended with more money, on ETHUSDT 19 of 20 did. What BTCUSDT shows is a trade worth about
three times the placebo's typical trade over the whole period, and more than `off` in each half. ETHUSDT shows that this did not carry over.

## The idea

This is a permutation test, an old tool of statistics (Fisher, 1935): to learn whether an order matters, compare it
with random orders of the same things. It is usually run once, after a backtest, to ask whether the result was luck.
Here it runs inside the strategy, on every closed candle, and its answer is the trading decision.

What it isolates is the *order* of the moves. The rise over the week, the volatility, the share of up candles and the
size of the largest one are the same in every shuffle, so none of them can make the test pass. A filter built on any of
those answers a different question.

Two facts follow from the arithmetic:

- An even rise does not pass. If every move is the same, every order is the same, everything ties, and ties count
  against passing.
- A week with one dominant fall does not pass either, because no order can avoid that fall. The test passes when
  several falls came apart from each other and each was repaired before the next, in a week where chance would usually
  have put some of them together.

The trading claim on top is modest and may be wrong: that a week whose falls were repaired unusually fast shows buyers
stepping in, and that they are still there for a while. The marks above are there to find out.

## Rules

On each closed candle:

| Part | Rule |
| --- | --- |
| Window | the last 43 closes, which make 42 log returns (7 days) |
| Rising | the returns add up to more than 0, otherwise nothing happens |
| Worst fall | walk the returns from 0, keep the running high (the start counts), take the largest distance below it |
| Test | 999 Fisher-Yates shuffles; `p = (1 + orders with a worst fall no larger than the real one) / 1000` |
| Room | the 950th of the 999 worst falls sorted from small to large (95 %) |
| Entry | flat, no order working, `p <= 0.05`, room above 0: a market-to-limit buy for the next candle's open |
| Size | `min(1 % of equity / (close x drop), 50 % of equity / close)`, with `drop = 1 - exp(-room)`, rounded down to the lot |
| Stop | one resting stop order for everything held, at `highest close since the signal x exp(-room)`; it goes out with the first fill and never moves down; room stays as measured at entry |
| Entry below the stop | sold at once |
| Time exit | after 42 closed candles the stop is taken off, and once that is confirmed everything is sold at the next open; what a thin candle leaves over is tried again at each open, with the stop back in between |
| Next entry | from the first closed candle after the position is gone |

What limits a loss: 1 % of equity to the first stop, before fees and gaps; never more than 50 % of equity in the coin;
one position; no adding; no borrowing; seven days at most.

Nothing looks ahead. The test ends with the candle that has just closed, and the order it sends fills in the next one.
Prices, sizes and balances are `decimal`. `double` is used only for logs, `p` and room.

**The same run every time.** The shuffles come from SplitMix64, written out in `ShuffleRule.cs`, started from
`seed XOR close time of the candle`. Each candle therefore has its own fixed shuffles, whatever ran before it, and a
restart needs no saved random state.

## Controls

The controls are the same code with one setting changed.

- **`mode: off`** skips the test and buys every week that rose. Same stop, size and time limit. It shows what the test adds.
- **`mode: placebo`** judges one more random shuffle in place of the real order, so it is about as picky as the real test and
  knows nothing about the real order. The room is identical to the real test's for the same seed and candle. It runs
  with 20 seeds, 20260101 to 20260120.
- **Buy and hold** at the strategy's own average exposure, worked out by `tool judge`.

What would prove the idea wrong:

- it does no better than the placebos: the order carries no information;
- it beats the placebos and still loses after fees: the effect is real and too small to use;
- it works in one half of the years only: most likely luck.

## Files

| File | What it is |
| --- | --- |
| `strategy/ShuffleRule.cs` | the whole rule with no Engine types in it: worst fall, shuffles, p, room, size, stop level |
| `strategy/` (rest) | the strategy, its settings and the plugin class |
| `backtest.json` | the submitted run |
| `evidence/btcusdt.json`, `evidence/ethusdt.json` | the submitted settings beside `off` and 20 placebos, on each market |
| `evidence/sample.json` | the same settings on the Engine's sample catalog, to see it run without a download |
| `tool/` | `calibrate` (mark 1), `binance` (builds the catalog), `check` (replays one result), `judge` (marks 2 to 6) |
| `tests/` | the rule by hand, end-to-end backtests on written candles, the controls, and the judge's own arithmetic |
| `result.json` | the Engine's result of the submitted run |
| `evidence/results/` | the output of `calibrate`, `check` and `judge`, and the table the Engine wrote for each batch |
| `CHANGES.md` | where this differs from the first written design, and why |

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root (the same lines work in PowerShell):

```sh
# tests
dotnet test examples/community/sireadell-shuffle-test/tests -c Release

# build the strategy into a plugin folder
dotnet build examples/community/sireadell-shuffle-test/strategy -c Release -o ./data/shuffle-test/plugins/shuffle-test

# mark 1: how often the test passes on candles whose order means nothing
dotnet run --project examples/community/sireadell-shuffle-test/tool -c Release -- calibrate

# the candles: 72 monthly files per market from Binance's public archive, no account needed
dotnet run --project examples/community/sireadell-shuffle-test/tool -c Release -- binance --symbol BTCUSDT --out ./data/shuffle-test/binance --catalog ./data/shuffle-test/catalog-binance
dotnet run --project examples/community/sireadell-shuffle-test/tool -c Release -- binance --symbol ETHUSDT --out ./data/shuffle-test/binance --catalog ./data/shuffle-test/catalog-binance

# the submitted run and an independent replay of it
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/shuffle-test/plugins backtest --config examples/community/sireadell-shuffle-test/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-shuffle-test/tool -c Release -- check --config examples/community/sireadell-shuffle-test/backtest.json --result ./reports/sireadell-shuffle-test/result.json

# marks 2 to 6: the submitted settings, off and 20 placebos, then the verdict
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/shuffle-test/plugins backtest --config examples/community/sireadell-shuffle-test/evidence/btcusdt.json
dotnet run --project examples/community/sireadell-shuffle-test/tool -c Release -- judge --batch examples/community/sireadell-shuffle-test/evidence/btcusdt.json --reports ./data/shuffle-test/reports/btcusdt
```

For ETHUSDT, repeat the last two with `ethusdt` in place of `btcusdt`. `--log-level Information` prints one line per
test: time, net, actual, room, p and the decision.

To see it run without a download:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/shuffle-test/plugins backtest --config examples/community/sireadell-shuffle-test/evidence/sample.json --output ./reports
```

That catalog is made of independent random steps with an upward drift. It has no order to find, so a profit there says
nothing about the idea.

**The data.** `binance` downloads the 4-hour spot candles of January 2020 to December 2025 from `data.binance.vision`,
checks each file against the SHA-256 Binance publishes beside it, reports gaps, and prints a fingerprint of the candles
so that two people can confirm they used the same input.

Fingerprint, BTCUSDT: `9015850e0c4890db76d7f2b928f660062611e7031a1ce976cd2d265d98a7b17f` (13,151 candles, 1 gap)

Fingerprint, ETHUSDT: `6f57d62e3007fb33d2f864c698e6a5c0634e3693568c5a66f0fa66521e682627` (13,151 candles, 1 gap)

**The replay.** `check` rebuilds cash and coin from the fills alone and compares the account with the Engine's equity
curve at every candle. It also checks that every fill lies inside its candle, and works out each trade's size again
from the candles before it. `judge` does the same for all 22 runs and refuses to give a verdict if any of them
disagrees. It uses `ShuffleRule.cs` for the room, so it checks the accounting and the order handling, not the rule; the
hand-worked tests check the rule.

Output of `check`:

```text
13151 candles, 132 fills, 66 closed trades, return 34.18 %, largest fall 5.36 %, average exposure 2.5 %
PASS equity curve: 13151 points compared, largest gap 0
PASS fills inside their candle: 132 of 132
PASS trade sizes: 66 exactly as the rule gives, 0 smaller (part filled), 0 larger
```

## Limits

- **One of nine.** Nine rules were frozen together in that commit and all nine were then run. Three met their marks
  (`168-clocks`, `shuffle-test`, `rent-clock`) and six did not. With nine tries, one pass by luck is more likely than with one.
- **Not an unseen history.** BTCUSDT prices of these years were used before in our entry #3844. This rule was never run on
  them before the marks were published.
- **On real markets p is a score, not a probability.** Calm and wild hours come in clusters, which random orders break
  up, so more or fewer than 5 % of weeks may pass even when nothing useful is there. Mark 1 shows the test is honest on
  independent moves. The placebo is a comparison, and does not repair this.
- **Passes come in clumps.** Neighbouring windows share 41 of 42 moves, so the trades are not independent and 40 trades
  hold less evidence than 40 separate experiments would.
- **It may buy late.** A week of quickly repaired falls is also what the end of a climb can look like.
- **Closes only.** The test does not see the wicks inside a candle, but the stop does, so the stop is hit more often than
  the 5 % its distance suggests.
- **Gaps.** If the price opens beyond the stop, the sale is at the open, and the loss is more than 1 %.
- **Missing candles** count as one move between the closes on either side of the gap.
- **When it is stopped**, it cancels its orders and leaves the coin in the account, with no stop at the exchange until it
  runs again. Its state is saved and restored, and the first closed candle after a restart puts the stop back.
- One market decides the marks, with one stretch of history. Past prices do not promise future ones.
