# Changes

## Before any data of 2024 or later was read

Made while moving the rule from the research notebook to the Engine, on 2020 to 2023 and on made-up data.

1. **The 1 % is a factor of 1.01**, not 0.01 in logarithms. The promise then reads as it is computed.
2. **Orders under 10 USDT are not sent.** Exchanges refuse them.
3. **A coin counts as gone after two whole days without a candle**, and is kept at its last price. The plan had been to sell
   before the announced last day, but the archive has no announcements.
4. **A stop with orders open no longer starts a new count.** Found by the restart test.
