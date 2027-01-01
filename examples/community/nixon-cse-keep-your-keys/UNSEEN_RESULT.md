# Result of the unseen test

**One of the five marks failed.** Mark 3 asked for a deepest fall of at most 60% of holding's. It was about 74% of it for bitcoin and 68% for ether. The other four passed, but mark 4 was only really tested once.

The marks are in [`PASS_MARKS.md`](PASS_MARKS.md), which has not changed since this pull request was opened on 1 January 2027 at 18:30:52 UTC. The prices for this test were downloaded from 18:31:47 UTC, and the test was run once, with the code of commit `b04a1bf`.

September 2018 to June 2022, starting with $100,000:

| # | Mark | Bitcoin | Ether | Passed |
|---|---|---|---|---|
| 1 | Worst loss if an exchange dies: 4.5% or less | 4.1% | 4.1% | Yes |
| 2 | Yearly cost against one exchange that never fails: 2.5% or less | 1.47% | -1.11% | Yes, but see the correction below |
| 3 | Deepest fall: at most 60% of holding's | 54.5%; the limit was 44.4% (holding: 74.1%) | 55.1%; the limit was 48.8% (holding: 81.3%) | **No** |
| 4 | KuCoin freeze: 1.1% or less written off, swaps finish | No swap fell inside it | No swap fell inside it | Yes, but it proves nothing |
| 4 | OKEx freeze: the same | No swap fell inside it | 1.00% written off, both swaps finished | Yes; only ether tested it |
| 5 | Worst loss: at most half of the test payment's | 4.1% against 21.2% | 4.1% against 21.3% | Yes |

| Final value | Bitcoin | Ether |
|---|---|---|
| Keep Your Keys | $514,808 | $944,007 |
| Small test payment, then the rest | $519,239 | $939,360 |
| Holding | $282,828 | $376,487 |

The final values were not a mark.

## What failed

For both coins the deepest fall ran from 26 June 2019 to the crash of 13 March 2020. The trend rules caused it, not the slices: with the same rules and all the money on one exchange, the deepest fall was 52.8% for bitcoin and 54.9% for ether. The 27.1% in the README comes from the years the rules were chosen on. Expect falls of more than half. The rules have not been changed in response.

## A mistake in the comparison for mark 2

The run that keeps everything on one exchange sent a new order every hour, even when the last one was still filling. In the thin markets of 2018 to 2020 a large order can take hours, so that run bought or sold too much and then traded back. This did not happen in the Keep Your Keys runs.

It is now fixed: that run waits for its order to finish. Mark 2 then reads:

| | Bitcoin | Ether |
|---|---|---|
| One exchange, final value as first run | $544,813 | $905,060 |
| One exchange, final value corrected | $547,892 | $851,394 |
| Yearly cost as first run | 1.47% | -1.11% |
| **Yearly cost corrected** | **1.61%** | **-2.73%** |

The mark passes either way. A negative cost means that Keep Your Keys ended higher. That is luck in the timing of the slices, not an advantage to expect. Every other figure on this page stays the same, and so does every figure in the README for 2022 to 2026.

One more thing shows in the log. In the test payment comparison, one swap for each coin was still filling two hours after the money was sent, so all three exchanges were marked late although none had failed. Nothing was written off, and mark 5 does not depend on it.

## Repeat it

The commands are at the end of [`PASS_MARKS.md`](PASS_MARKS.md). The current code prints the corrected mark 2; commit `b04a1bf` prints the first one. SHA-256 of the two prepared price files (`unseen/btc/candles.csv` and `unseen/eth/candles.csv`, 33,502 candles each):

```
btc 251b3fa25c1041f66d9a312f48a0c218bda1160b2c3e2e59e2f748c05c01dab2
eth b5e1772f96730660191afe85229fa55542474e72cc18f8f1a932adb63da657bd
```
