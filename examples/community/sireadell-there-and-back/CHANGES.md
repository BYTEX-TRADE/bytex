# Changes

## Before any data of 2024 or later was read

Made while moving the rule from the research notebook to the Engine, on 2020 to 2023 and on made-up data.

1. **The 1 % is a factor of 1.01**, not 0.01 in logarithms. The promise then reads as it is computed.
2. **Orders under 10 USDT are not sent.** Exchanges refuse them.
3. **A coin counts as gone after two whole days without a candle**, and is kept at its last price. The plan had been to sell
   before the announced last day, but the archive has no announcements.
4. **A stop with orders open no longer starts a new count.** Found by the restart test.

## After the results were seen

No rule, setting, run file or mark changed. The strategy's code is the same as in the commit before the data.

5. **The tool refuses to write into a catalog that already exists.** Running the importer or `sample` twice into one folder
   stored every candle twice, and `check` then failed. Found with the made-up data. No reported run was affected: their
   catalogs were each written once, and the figures of the submitted run before and after are the same (155 fills,
   101,908.00 USDT).
