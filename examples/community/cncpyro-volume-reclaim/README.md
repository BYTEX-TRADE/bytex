# Volume Reclaim

**What if a buy gets only a quarter of the size you planned?** Volume Reclaim sets a price ceiling overnight, lets a missed trade go, and protects only the inventory the simulator actually bought. Replaying the same decisions at 15-minute resolution cut the recent Bitstamp profit by more than half. The change came from three partial entries.

This is a C# community strategy for the Bytex backtest engine. It uses one long spot position at a time, simulated USD cash and public candles. No account, keys or live orders.

## Try it

**Start with the first command alone.** After the build, `check` replays [85 simulated round trips](executions.json) without any candle downloads. It answers a practical question. If the best trade never filled, how much more could execution cost before the strategy broke even?

The two 2021–November 2026 Bitstamp runs had **different best trades**. Removing the 15-minute run’s best trade leaves $0.33 in that run. An additional 0.01% cost on each remaining fill turns it into a $0.05 loss. Removing both winning dates from both runs leaves **−$13.51 hourly and −$5.11 at 15 minutes**. I would want prospective fill measurements before trusting either result. [Check the paired dates and costs](RESEARCH.md#what-would-erase-the-gain).

From the repository root on this branch, with .NET 10. Tested on Windows x64 using SDK 10.0.405 against engine commit [9a6856b](https://github.com/BYTEX-TRADE/bytex/commit/9a6856b11a0cf7aad80eb03e0866953200437563). The first build restores the engine's dependencies.

```sh
dotnet run --project examples/community/cncpyro-volume-reclaim -- check
dotnet run --project examples/community/cncpyro-volume-reclaim -- prepare
dotnet run --project src/Bytex.Cli -- --plugins bin/reclaim-v2/plugin backtest --config examples/community/cncpyro-volume-reclaim/backtest.json --output bin/review
dotnet run --project examples/community/cncpyro-volume-reclaim -- verify bin/review/volume-reclaim/result.json
```

[Recorded engine output](result.json) · [Configuration](backtest.json) · [All test runs and commands](RESEARCH.md) · [Offline examples](RESEARCH.md#eight-offline-execution-tests)

**Expected result** on Coinbase BTC-USD, January 2021 through November 2026, including the warmup. All money figures are simulated USD.

| Starting cash | Final cash | Net after fees | Fees | Largest loss | Max drawdown |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 10,000.00 | 10,106.40 | +106.40 | 4.39 | -9.84 | 47.19 (0.4655%) |

Of 50 buys, 27 expired unfilled. The other 23 opened positions and all 23 closed via stops. Ten won and 13 lost. The largest winner supplied 69.42 of the 106.40. The account gained **1.064% in total over nearly six years**. Much of the account sat in cash. The small sample, past design changes and simulated liquidity make this insufficient evidence of a reliable trading edge.

## How orders work

1. **Look for sustained demand.** At 00:00 UTC, use only completed six-hour bars. Weight their closes by base volume over the last 7, 28 and 84 days. Require the closing price to exceed the weekly mean, the weekly mean to exceed the four-week mean, and the four-week mean to exceed the twelve-week mean. Ties fail. These are proxies for traded prices within each bar.
2. **Wait for a pullback.** Freeze the current close P, the lowest low S of the last 14 days and the quantity. Send a Bytex `AtTheClose` buy limit at P for the **next** 06:00 UTC close. The ticket cannot use that bar's low or closing price in advance. A higher close expires without a buy. On hourly and 15-minute inputs the same frozen ticket is staged at 05:00 and 05:45 respectively because the order lasts one input bar.
3. **Protect the actual fill.** On a fill, submit a reduce-only sell stop tied to its position and quantity. The trigger can move up at each midnight to a higher trailing 14-day low. Bytex tests the active stop within each incoming bar. A fill at or below the planned stop, or missing or inconsistent protection, requests a market exit. A stop can slip or take multiple fills. It cannot guarantee the exit price.
4. **Reset.** After a missed order or observed exit, skip decisions for 24 hours including the boundary. No averaging down, shorts or leverage. Cancel remaining orders and request a close at the fixed end of the sample.

### Sizing in USD

[Auction.cs](Auction.cs) computes the smallest of three limits on quantity, then rounds down to eight decimal places. Skip invalid stops and quantities below 0.00001 units.

```text
entry value     300 / P
normal loss      10 / (P - S + 0.001 * (P + S))
stressed loss    15 / (P - S + 0.03 * P + 0.002 * (P + S))
```

The first loss estimate includes 10 basis points on each side. The second adds a further 3% of P to the price loss and doubles the fee rate. In the [gap example](RESEARCH.md#eight-offline-execution-tests) a stop at 97 executes at 82. The trade loses **20.58**, beyond both estimates.

### Data and execution

- `prepare` downloads [Coinbase Exchange](https://docs.cdp.coinbase.com/api-reference/exchange-api/rest-api/products/get-product-candles) BTC-USD, 8,640 six-hour candles opened from 2021-01-01 inclusive to 2026-12-01 exclusive UTC. Each event is stamped at its end. [Program.cs](Program.cs) builds the local catalog and stages the plugin. Raw prices and derived catalogs stay under `bin/reclaim-v2`.
- SHA-256 of ordered UTF-8 rows `openUnixSeconds,low,high,open,close,baseVolume`, invariant G29 decimals, LF including the last line, is `6EF00CCD91A985FD29D7A34FFFC328776415830396B0E5D403FA379B9D84BDC8`. Missing, duplicate or changed history fails preparation. If a provider revises history, inspect the mismatch in a clean checkout.
- SIM cash, netting, `ohlcPath`, 0.01 price tick, 0.00000001 quantity increment, 0.10% commission per fill, volume share 0.001, fill seed 27 and random slippage probability zero. Bar execution cannot capture the actual spread, order queue or latency. Rates are assumptions. No reuse of live credentials or state.
- [Checks.cs](Checks.cs) tests warmup, window boundaries, volume, aggregation, monotonic stops and 20,000 sizing cases. `verify` compares the full engine result except three runtime fields and reconciles the USD totals from fills. It also reprices purchases at their limits and stresses exit prices and costs.

## Why the revision matters

The [earlier strategy](https://github.com/cncpyro/bytex/tree/6ddea1aaee22bb24fdd5ceddb1c730551dc9a219/examples/community/cncpyro-volume-reclaim) bought recoveries from a three-day low. A limit improved its results, but an exit evaluated on closing prices could still overshoot its budget. On the same continuous BTC dates, that version lost 101.87 with 220.16 drawdown. This revision changes the signal, trade frequency, sizing, execution and exit together. The [research notes](RESEARCH.md) separate the design data from the additional markets and show losses, passive comparisons and stress tests.

AI assisted with implementation, testing and documentation. All performance figures are from local simulations or labeled calculations.
