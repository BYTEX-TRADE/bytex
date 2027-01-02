# Changes

## Before any market data was read

Made on hand-written and made-up data.

1. **The brake starts from the opening balance.** The first version took the first midnight as its best, so a loss on day
   one was not counted.
2. **Mark 3 asks about the worst coin, and the comparison of totals became the extra mark 7.** A rule with a limit on its
   worst case should be judged on its worst case. Whether it also wins on average is worth knowing, and is reported.

## After the results were seen

3. **`maxSlot` was added, off by default.** The second set failed its drawdown mark, and its run with dearer fills lost the
   whole account, because a coin can outgrow its share within a month. The judged runs do not use the limit. The three runs
   that do (`a-limit`, `b-limit`, `b-costly-limit`) are not a test. One value was tried, 0.21.

The fills of the submitted run are the same with the final code as with the code committed before the data.

## In the tool, while the data was being read

These change no rule, no mark and no result.

4. **DOT prices may have six decimals.** The importer allowed four, met a price with six and stopped, as it should.
5. **`check` knows the dearer fees**, and prints how long the short side was above the account's equity and by how much
   legs differed.
