# BTC impulse with ETH confirmation

This C# strategy asks whether a large four-hour BTC move continues when it follows an earlier move in the same direction and ETH moves with it. It trades only Bybit's linear BTCUSDT perpetual. The ETHUSDT perpetual supplies confirmation.

## Decisions

1. Match the two closes by UTC timestamp. Ignore stale bars, revisions and duplicates. When a later timestamp reveals a missing bar, request a flat account and rebuild history. No previous ETH close can stand in for a missing one.
2. Measure BTC true range from the lower of low and previous close to the higher of high and previous close. The signal candle must span at least twice the median of the **preceding** 42 true ranges (seven days). A complete reference needs 43 closes before the signal candle.
3. For a long, require two successive BTC close increases, a close strictly above the previous high and in the top quarter of the current candle, and a rising ETH close. Reverse the tests for shorts. A flat ETH close vetoes either side. Only the first signal in a same-direction sequence can enter. An open position or pending order consumes the signal.
4. Set the initial stop distance to 1.5 times the average of the most recent 18 true ranges **including** the signal candle. Divide 0.5% of the current USDT balance by that distance. Cap exposure at half the balance, round down to 0.001 BTC, and enforce contract limits.
5. Test the previous stop on each close. While in the trade, tighten the stop to two current average ranges behind the close if that improves it. Exit after 30 bars (five days) at the latest. There is no target. Close-based stops can overshoot, and a gap in a confirmation feed can delay an exit. Request a flat account one bar before the end of the replay.

For example, suppose the previous BTC closes are 99 and 100, the last high is 101, and the median true range is 2. A candle spanning 100 to 104 and closing at 103 meets both the range and upper-quarter thresholds. It qualifies if ETH also rises. The offline tests cover these boundaries in both directions.

## Historical results

Each period starts flat with 10,000 USDT and fresh history. Returns include fees and funding. The engine's maximum drawdown at this commit uses its trading equity curve, which excludes funding.

| Period | Trades | Wins | Final USDT | Return | Max drawdown | Extra costs | Without best trade |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Apr–Dec 2021 | 24 | 10 | 10715.41 | +7.15% | 2.16% | +6.74% | +2.62% |
| 2022 | 40 | 16 | 10586.30 | +5.86% | 4.63% | +4.84% | +1.85% |
| 2023 | 46 | 18 | 11718.77 | +17.19% | 6.30% | +15.52% | +7.22% |
| 2024 | 43 | 22 | 11073.11 | +10.73% | 4.48% | +9.65% | +6.26% |
| 2025 | 44 | 19 | 10750.97 | +7.51% | 6.00% | +5.99% | +2.79% |
| Jan–Nov 2026 | 39 | 11 | 10689.86 | +6.90% | 6.52% | +5.62% | −2.60% |

All six runs ended flat. The submitted 2025 result has 88 fills and 151.88108078 USDT in commissions. Trading P&L of 762.95521922 USDT already includes fees. Net funding of −11.98251258 USDT brings the account gain to 750.97270664 USDT.

The last two columns are separate sensitivity checks. One deducts another observed taker commission and another 0.10 USDT per BTC on each fill. The other subtracts the largest trade's P&L including its funding. Both hold all remaining trades and quantities fixed. In 2026 a single August long earned 949.89 USDT, more than the entire period's gain.

**Selection limits.** Three initial screens compared relative moves, candle ranges and session levels across BTC and ETH. Each covered 18 rules, three lookbacks and three exits on each market. A final BTC screen examined four filters, three lookbacks and five exit settings. I ranked on 2022–2025, including the effect of removing the best trade under higher costs. I checked finalists on April–December 2021 and January–November 2026. Because earlier comparisons informed the last screen, these periods are exploratory. The selection process can favor luck. A separate calculation without ETH confirmation improved 2021, hurt 2022–2025 and left 2026 unchanged.

## Reproduce

Use Bash, Python 3 and .NET 10 at engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. Run from the repository root. Only the downloader needs public Bybit access. It checks every timestamp from the V5 linear klines and BTC funding history before publishing the catalog. Start with fresh catalog paths and reuse completed downloads.

```bash
set -eu
ex=examples/community/astrorehan-btc-impulse
cli=src/Bytex.Cli/bin/Release/net10.0/bytex
dotnet build src/Bytex.Cli -c Release --disable-build-servers
dotnet build "$ex" -c Release --disable-build-servers -warnaserror
dotnet run --file "$ex/Check.cs" -c Release --disable-build-servers
dotnet run --file "$ex/Fetch.cs" -c Release --disable-build-servers -- "$ex/obj/2025" 2025
"$cli" --plugins "$ex/bin/Release/net10.0" backtest --config "$ex/backtest.json" --output "$ex/obj/base"
python3 "$ex/verify.py"
```

For the other periods use the same plugin and parameters.

```bash
for year in 2021 2022 2023 2024 2026; do
  dotnet run --file "$ex/Fetch.cs" -c Release --disable-build-servers -- "$ex/obj/$year" "$year"
done
python3 "$ex/verify.py" 2021 2022 2023 2024 2026
for year in 2021 2022 2023 2024 2025 2026; do
  sha256sum "$ex/obj/$year"/{bars,funding}/*/segments/*.parquet "$ex/obj/$year"/instruments/*.json
done
```

The first window begins on April 1, 2021 because the available ETH bars start in March. Later windows start January 1. Each excludes its starting midnight UTC and includes the following January 1 at midnight, except 2026 which ends December 1 at midnight. Funding settles every eight hours using the latest bar close as a mark proxy. BTC and ETH prices use fixed ticks of 0.10 and 0.01 USDT. Contract filters and fee assumptions stay fixed across years.

The simulation uses 1× leverage, an OHLC path, 1% bar participation, 100 ms latency, one adverse tick per fill, seed 42 and maker/taker fees of 2/5.5 basis points. All fills are taker fills. Each run is repeated, ignoring only three wall-clock fields. The verifier checks all entry and exit times and sides against independent decision hashes, reconciles balances to within one cent and checks the submitted report. Two 2025 controls swap the bar feeds and omit ETH. Reordering must preserve fills and balances. Without ETH there must be no orders.

## SHA-256 checksums

For each year the rows are BTC bars, ETH bars, BTC funding, the BTC instrument and the ETH instrument. Segment filenames change on each download.

```text
2021 7f7486bbb82f84eab43c0f9cafe4ff3f98228e5ed0044013d11f16313990e45f
2021 781704336a6b9d7fd3b814fe26f13c640c5755cdb697dee1a178be30674008e3
2021 6f990ae1d08fb0997183569d8dc83c5bd31dc34454b21bafa544c34f4ca750a6
2021 395c818b90a853c6fbbb4bffe64a332e7540738ed6b3edd85f1b5a70780efc38
2021 4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5
2022 734fc548943443867bd2938570a2a5dd7770738e208997a50386c1cfb3545207
2022 ff59351b5017e7127231ca8a75fad6a2027ab85d521b9e23acf8f140783d03d6
2022 d8d48582c90e5f921bca48a192b9afd7d7f6473ab84dc5280a8fbf1a55ae73fa
2022 395c818b90a853c6fbbb4bffe64a332e7540738ed6b3edd85f1b5a70780efc38
2022 4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5
2023 0a65b2f64a7edab39cd5fb152bffb09d1e949c6a6e69d0de13d5ca89f24f340e
2023 2931f5c0611a525121e7f1710946109a47b97e7efa9957ae516c0357e6d3d8de
2023 c3d5f8398e6a95ad01b35756a81e4326e0c81ba674a968718439a38a81dc3fc0
2023 395c818b90a853c6fbbb4bffe64a332e7540738ed6b3edd85f1b5a70780efc38
2023 4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5
2024 faf801d70c57680d8c1e26d093b926bc941e2e06d6f5bb7c752849db52cf253a
2024 a3bbf2b1a1e0dd9bf99747e34d75d2fe9e5ee1161809d192256828023825bf4b
2024 916a8cdf27fb78acefdec932d57c2c6b53c189d423b8571575c907658937a553
2024 395c818b90a853c6fbbb4bffe64a332e7540738ed6b3edd85f1b5a70780efc38
2024 4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5
2025 2b5b6f38311954532308495f0b8ee8619d0011a3aa098cb77afacf16eaa5b603
2025 2381754ec9c9512fdb5718fda30626a000cb47cf57741c7a9ac91bc47176dc95
2025 397ff17179b22beb4a1069e98c4f3f0ce24e512ce0f67f08e22248dcebeb640e
2025 395c818b90a853c6fbbb4bffe64a332e7540738ed6b3edd85f1b5a70780efc38
2025 4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5
2026 f81f39b80e48475db9b9036b20d6bdd7e1341ad7f7c675fb26d48e6ddbcf1db7
2026 ec603ecd5c11b7dbd2ebf7f04fc394254c0833e8f2fedd64a72df08538fdfc91
2026 78a8414267333ba43ddc84d01c5c1303815ad8fcf982a355b8c1efecec5b54b3
2026 395c818b90a853c6fbbb4bffe64a332e7540738ed6b3edd85f1b5a70780efc38
2026 4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5
```
