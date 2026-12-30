# Verification of the revised guard

BYTEX commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK
10.0.405. The CLI accepted the document with `EVALUATION_ON_TICKS`
and `NO_EXIT`. Both backtests used the supplied cash account and the
same six verified Binance series. The two JSON results differed only in
`runStarted`, `runFinished` and `elapsedSeconds`. Both matched the
earlier historical run on all other fields.

| Check | Observed result |
| --- | --- |
| USD1/USDT historical replay | 95,232 bars, three orders, eleven fills, no strategy faults |
| Cash ledger after sales | 0 USD1 and 9,900.5895 USDT |
| Cash ledger after buyback | 9,810.31 USD1 and 89.23630686 USDT |
| Fees | 19.71205164 USDT |
| Partial recovery test | At 0.995 no sale, at 0.990 one 5,000 sale, followed by a buy after cooldown |
| Two gradual drops | The second exit finished with 0 USD1 |
| Gap to 0.970 followed by a later drop | The second exit finished with 0 USD1 |

The last three cases use `test_strategy.py` with synthetic candles and
healthy higher-timeframe closes. The command is in the README.

## Additional synthetic stress test

The minute series was extended separately from the submitted historical
result. Starting at 00:00 UTC on 1 December, append five minute bars at
1.000, one at 0.994, one at 0.989 and thirty at 0.970. Each bar has
identical OHLC values and volume 1,000,000. Keep the other series unchanged.

The earlier guard left 6,964.96 USD1. The revised guard sold 189.69,
379.38, 758.76, 1,517.52, 3,035.04 and 3,929.92 USD1 over eight minutes.
It ended with 0 USD1 and 9,607.47002538 USDT. Most units sold at 0.970.
These results depend on the assumed price path and available volume.

Live trading, tick feeds, interrupted orders and recovery after a process
restart were outside these tests. No exchange orders were sent.
