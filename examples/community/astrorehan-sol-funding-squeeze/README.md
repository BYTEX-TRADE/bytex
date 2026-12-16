# SOL funding squeeze

A new two-day high while shorts pay funding can leave traders on the wrong side of the move. The mirror case is a new low while longs pay. This C# example tests whether price continues in the breakout direction on Bybit's linear SOLUSDT perpetual. Funding is a proxy for positioning. The data cannot tell us whether anyone was liquidated.

## Signal and risk

- On each four-hour close, compare the latest price with the previous 12 closes. Buy a strict new high if the latest eligible funding rate is negative. Sell a strict new low if it is positive. A zero or missing rate disables entry. The rate must be strictly earlier than the bar and at most eight hours old. At 16:00 UTC the 08:00 settlement is eligible even if the 16:00 update arrives first.
- Take the first qualifying close in a run. Consume subsequent records on the same side until the condition clears. Keep observing while invested, with no pyramiding or immediate reversal. A bar gap resets the windows and requests a flat position.
- Compute each true range as the high or previous close, whichever is larger, minus the smaller of the low and previous close. Use 1.5 times the arithmetic mean of the last 18 ranges including the signal candle as the initial risk distance. The first decision requires 19 closes.
- Risk 0.5% of the current USDT balance over that distance. Cap notional at half the balance, round down to 0.1 SOL, and check the contract limits. For a 10,000 USDT balance, a 150 USDT close and a mean range of 2, the distance is 3 and the size is 16.6 SOL. A long exits on a close at or below 147 or at or above 156.
- Exit after 12 bars (48 hours) if neither threshold has fired. A later funding change does not force an exit. Stops are evaluated at closes, so losses can exceed the budget. Request a flat account one bar before each period ends.

## What the replay showed

| Period | Trades | Winners | Final USDT | Net return | Engine max drawdown | Extra-cost return |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2023 | 96 | 47 | 10355.17 | +3.55% | 5.86% | +0.74% |
| 2024 | 95 | 44 | 10424.59 | +4.25% | 5.29% | +2.77% |
| 2025 | 97 | 48 | 10685.32 | +6.85% | 3.81% | +5.15% |
| Jan–Nov 2026 | 79 | 39 | 10475.26 | +4.75% | 6.53% | +2.70% |

All four accounts finished flat. In the submitted 2025 run, 194 fills incurred 153.21352970 USDT in commissions. Trading P&L after commissions was 687.04447030 USDT. Net funding of −1.72710050 USDT brought the account from 10,000 to 10,685.31736980 USDT. The engine's return and drawdown at this commit exclude funding. The table uses the funded balance for returns and the engine's trading curve for drawdown. The last column deducts another taker commission and one more adverse tick on each recorded fill while holding sizes and execution times fixed.

**Selection and limitations.** I screened 14 signal rules across three windows and three exit rules on 2025 candles. I used January–November 2026 to narrow that list and 2024 to compare finalists, including their dependence on the single best trade. I checked 2023 only after choosing this rule. That earlier period is a retrospective check. All four windows share a market, and selection among 126 combinations can favor luck. In 2023 the extra-cost check leaves less than 1% and the largest winning trade alone earned about 280 USDT before funding.

The replay applies a fixed 0.01 USDT tick to every year. Some earlier candles carry a third decimal. Bytex rounds them to the nearest tick with ties to even. In the independent 2023 calculation, retaining that third decimal moved one exit a bar earlier and lowered return to about 3.42%. The verification hashes use the same tick as the engine.

## Replay

Run from the repository root at engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` with .NET 10, Bash and Python 3. The plugin runs offline. Only the file-based downloader needs public Bybit access. It calls the V5 linear kline and funding history endpoints for SOLUSDT, checks every timestamp and refuses to append to an existing catalog. Reuse completed catalogs. If the venue rate limits a request, retry the incomplete period later.

```bash
set -eu
ex=examples/community/astrorehan-sol-funding-squeeze
cli=src/Bytex.Cli/bin/Release/net10.0/bytex
dotnet build src/Bytex.Cli -c Release --disable-build-servers
dotnet build "$ex" -c Release --disable-build-servers -warnaserror
dotnet run --file "$ex/Check.cs" -c Release --disable-build-servers
dotnet run --file "$ex/Fetch.cs" -c Release --disable-build-servers -- "$ex/obj/2025" 2025
"$cli" --plugins "$ex/bin/Release/net10.0" backtest --config "$ex/backtest.json" --output "$ex/obj/reports"
python3 "$ex/verify.py"
```

For the other periods use the same plugin. Each period starts flat with fresh history and 10,000 USDT at 1× leverage. The simulator follows an OHLC path with 1% volume participation, 100 ms latency, one adverse tick of 0.01 USDT and fill seed 42. Contract filters are fixed. Maker and taker fees are 2 and 5.5 basis points. All fills are taker fills. The venue uses the bar close as the funding mark proxy.

```bash
for year in 2023 2024 2026; do
  dotnet run --file "$ex/Fetch.cs" -c Release --disable-build-servers -- "$ex/obj/$year" "$year"
done
python3 "$ex/verify.py" 2023 2024 2026
for year in 2023 2024 2025 2026; do
  sha256sum "$ex/obj/$year"/{bars,funding}/*/segments/*.parquet "$ex/obj/$year"/instruments/*.json
done
```

The windows exclude January 1 at midnight UTC and include the following January 1 at midnight, except 2026 which ends on December 1 at midnight. The verifier repeats each run and ignores only three wall-clock fields. It checks entry and exit times and directions against an independent calculation on raw candles, reconciles commissions and funding, and compares the 2025 runs with the submitted report. Two controls reverse the feed order and remove funding. Reversing the feeds must preserve the fills. Removing funding must leave the account idle.

## Input checksums

SHA-256 for the bars, funding and instrument payloads respectively. Segment filenames change with each download.

```text
2023 d8a5c29b17bd8fbfcfeb51309b8155d9947c38de2bbc8216d36222a81816110b
2023 1c562d54a1adbe256d335a42d6484a12eeb4e31fec71458a12c7ecd059fbeefd
2023 83fa7f0bee66439acb45e2e9256e4e672641b0e0fa25aa8b5b97a4472530e141
2024 be83bf0a107900f5f384e59d3bbeb4ab0cd32cdef86f2587b8da116876a1b183
2024 4843d10b1d2d59b229d8bba4b14084e57010d1bdd5d5c941db6627c76fa09dc1
2024 85e4758c965f3430b16554ada1dacdfe2824cf078c4e7d0a37cc639eed024172
2025 e90fbebeb1e61cf90f00c963f48fc45d9f51b0e497defafed1d43aadbd988628
2025 9418ff759bff9b99d75104bcab7bbcca568e1e35470383996ddfba1e7d8bc48b
2025 6bf3387f6886aa944629105dca1dcfefb04948952de88ad1fe38a71cac3babd2
2026 74a642f9f77405e3a9ebe9c043085e2782d2089d33156286c8e14bbff59be200
2026 e45dea19c916015ff539a8ccf504eb36e155fc0d92216d13910ca3d038873292
2026 622a99de46747646f87827113db5b850cd1b8a0244e6f09a41411065d217f9f5
```
