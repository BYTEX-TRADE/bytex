# Trading the midpoint of SOL's busiest four-hour candle

A candle with unusually high volume can mark a price area many traders care about. This C# example tests whether crossing the middle of that area on renewed volume gives a move room to continue. It trades the Bybit SOLUSDT linear perpetual in both directions. A candle's midpoint is a price reference. It does not tell us how much traded at that exact price.

## Decisions

1. Find the highest-volume candle among the **previous 42 completed four-hour bars** (seven days). Break volume ties in favor of the oldest. Use the midpoint of its high and low. Wait until it is at least three bars old. The current bar cannot set its own reference.
2. Require volume strictly above the median of those 42 observations, the average of ranks 21 and 22. Buy when the previous close was at or below the midpoint and this close is above it. Sell on the reverse crossing. Both closes use the same midpoint, even when the oldest candle rolls out. Ignore repeated signals in the same direction until the condition clears. Signals while busy are consumed.
3. Average the most recent 18 true ranges including the signal bar. Each range spans the higher of high and previous close to the lower of low and previous close. Start the stop 1.5 mean ranges from the signal close. Divide 0.5% of current USDT balance by this distance, cap notional at 50% of balance, round down to 0.1 SOL and enforce contract limits.
4. Check the previous stop at each close. If still in the position, tighten it to two current mean ranges behind the close when that improves it. Exit after 30 bars (five days) regardless. The stop never loosens. There is no fixed profit target. Bar-close exits can lose more than the budget. Ignore revisions and stale bars. A gap resets history and requests a flat account. Flatten one bar before the end of each replay.

For example, the busiest bar spans 140 to 150. A move from 144 to 146 with sufficient volume crosses 145. If the mean range is 2, the opening stop is 143 and a 10,000 USDT balance buys 16.6 SOL. A close at 152 with the same mean range raises the stop to 148.

## Replay results

| Period | Trades | Winners | Final USDT | Net return | Engine drawdown | Return with extra costs |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2022 | 39 | 19 | 10472.12 | +4.72% | 3.07% | +4.02% |
| 2023 | 46 | 17 | 11259.16 | +12.59% | 4.16% | +11.33% |
| 2024 | 44 | 21 | 11181.80 | +11.82% | 2.62% | +11.06% |
| 2025 | 43 | 19 | 11133.36 | +11.33% | 4.60% | +10.58% |
| Jan–Nov 2026 | 52 | 16 | 10932.17 | +9.32% | 5.42% | +7.92% |

All accounts ended flat. The submitted 2025 result has 86 fills and 67.87837760 USDT in commissions. Net trading P&L of 1,139.27162240 USDT already includes those fees. Subtracting 5.90880213 USDT in net funding costs gives the account gain of 1,133.36282027 USDT. At this revision the engine's drawdown excludes funding. Returns use ending balances including funding. The last column charges one additional taker fee and adverse tick on each recorded fill without resizing.

**Selection and limitations.** I compared 16 signals, three windows and three exits on BTC, ETH and SOL in 2023–2025. I ranked candidates by their weakest result under extra costs or after subtracting their best trade. I then checked the five finalists on 2022 and January–November 2026. The seven-day volume midpoint rule ranked first in the initial screen. Trying 432 combinations can favor luck, and the five windows share a market.

The largest 2026 trade earned 857.25 USDT including funding, about 92% of that period's gain. Simply subtracting it leaves 74.91 USDT before any additional cost stress. This strategy depends on allowing a few large moves to run. Four-hour closes can hide large intrabar losses.

## Reproduce the submitted run

Use Bash, Python 3 and .NET 10 from the root of engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. Only the downloader needs public Bybit access. Each download requires a new catalog directory. Reuse a verified catalog when rerunning. The fetcher calls V5 linear SOLUSDT kline and funding history and checks each timestamp before publishing the archive.

```bash
set -eu
ex=examples/community/astrorehan-sol-volume-pivot
cli=src/Bytex.Cli/bin/Release/net10.0/bytex
dotnet build src/Bytex.Cli -c Release --disable-build-servers
dotnet build "$ex" -c Release --disable-build-servers -warnaserror
dotnet run --file "$ex/Check.cs" -c Release --disable-build-servers
dotnet run --file "$ex/Fetch.cs" -c Release --disable-build-servers -- "$ex/obj/2025" 2025
"$cli" --plugins "$ex/bin/Release/net10.0" backtest --config "$ex/backtest.json" --output "$ex/obj/base"
python3 "$ex/verify.py"
```

For the other years, use the same plugin and unchanged signal parameters.

```bash
for year in 2022 2023 2024 2026; do
  dotnet run --file "$ex/Fetch.cs" -c Release --disable-build-servers -- "$ex/obj/$year" "$year"
done
python3 "$ex/verify.py" 2022 2023 2024 2026
for year in 2022 2023 2024 2025 2026; do
  sha256sum "$ex/obj/$year"/{bars,funding}/*/segments/*.parquet "$ex/obj/$year"/instruments/*.json
done
```

Each run starts flat with 10,000 USDT at 1× leverage and a fresh window. The simulator uses an OHLC path, a 1% volume cap, 100 ms latency, one adverse tick and seed 42. Maker and taker fees are 2 and 5.5 basis points. All fills are taker fills. Contract filters stay fixed. Earlier prices with a third decimal are rounded to the nearest 0.01 USDT with ties to even.

Bar closes start after January 1 at 00:00 UTC and include the following January 1 at 00:00, except 2026 which ends December 1 at 00:00. Funding settles every eight hours except between November 10 and December 20, 2022 at 08:00 UTC, when the interval was two hours. The 2022 replay includes all 1,455 settlements. The simulator uses the last available close as a funding mark proxy, including settlements between bars.

The verifier checks each catalog and repeats each run. It excludes only the three wall-clock fields, compares all trade times and sides against independent decision hashes, checks the ending balance to one cent and reconciles commissions and funding. The 2025 controls reverse the feed order and remove funding. Reversing the feeds should leave fills unchanged. Removing funding can affect sizing but should preserve the timing and direction of the trades.

## Input SHA-256

For each year the rows are bars, funding and the instrument definition, in command order. Segment filenames change on download.

```text
2022 1a6716d7fa63680a6626756dcfd0dab9930e1740948f0aed6bd623912079fe5a
2022 7df441df694318f2bb33e455dbd658add16a9d2661361f4392b81a611e0ddc27
2022 ae28065a287f197a97b49c4d6d36885dea74af95bfa23637d71f29e7991be5e3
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
