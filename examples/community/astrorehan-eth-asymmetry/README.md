# ETH directional asymmetry

This C# strategy trades the Bybit ETHUSDT linear perpetual on four-hour last-price candles. It asks whether a few unusually large moves in one direction precede another break in that direction. Squaring changes gives large moves more weight. For example, a single +10 USDT change outweighs 41 declines of 1 USDT each, even though the week lost 31 USDT.

## Rules

- Use the previous 42 close-to-close changes (43 completed bars). Sum the squared USDT changes separately for gains and losses. The larger sum must exceed twice the smaller. Ignore the current candle when computing these sums and the previous 42 volumes' median.
- Go long when gains dominate and the current close exceeds the previous high. Go short when losses dominate and it breaks the previous low. Require volume above the median and a close strictly between the 25% and 75% levels of the current candle. This skips breakouts that finish at an extreme.
- Only act on the first signal in a consecutive run of the same direction. Update the signal even while busy. Hold at most one position. Ignore revisions and stale bars. A gap triggers an exit and a fresh warm-up.
- Let R be the arithmetic mean of 18 true ranges including the signal candle. The initial stop is 1.5R from the signal close. Size for 0.5% of current balance at that distance, cap entry notional at 50% of balance and round down to the lot step.
- Check the existing stop at each close, then tighten it to trail by 2R using the updated R. Exit after 30 bars at the latest. Flatten one bar before the replay ends. All orders are market orders. Gaps, fees and close-only stops can make losses exceed the sizing budget.

## Reproduce 2025

Run from the repository root on Linux with .NET 10 and Python 3.11+ (standard library). The Engine revision is `a0e400c3438e29dd0839bca6b081491c097606b2`. Fetch needs access to the public Bybit V5 linear kline and funding history endpoints. It checks every four-hour bar and eight-hour settlement timestamp and refuses to overwrite an existing catalog. Reuse an existing catalog by skipping its fetch command.

```sh
d=examples/community/astrorehan-eth-asymmetry
dotnet build src/Bytex.Cli -c Release
dotnet build "$d" -c Release
dotnet run --file "$d/Check.cs" -c Release
dotnet run --file "$d/Fetch.cs" -c Release -- "$d/obj/2025" 2025
cli=src/Bytex.Cli/bin/Release/net10.0/bytex
"$cli" --plugins "$d/bin/Release/net10.0" backtest --config "$d/backtest.json" --output "$d/obj/base"
python3 "$d/verify.py" 2025
```

The submitted `result.json` is the CLI output from `obj/base/eth-asymmetry-2025/`. The replay covers 2025-01-01 00:00 through 2026-01-01 00:00 UTC, excluding the first timestamp and including the last. The configuration starts with 10,000 USDT, 1x leverage and netting. It uses an OHLC path, 1% bar volume share, 100 ms latency, slippage probability 1, seed 42 and maker/taker fees of 0.02%/0.055%. The contract uses a fixed 0.01 USDT tick and 0.01 ETH step throughout. These are replay assumptions. Historical venue rules may differ.

Keep bars before funding in the configuration. At shared timestamps the Engine uses the latest available price. Reversing the feeds leaves all 64 fills unchanged in 2025 but lowers the ending balance by 0.00903268 USDT.

The 32 closed trades (11 wins, 21 losses) earned 1,123.23479618 USDT after 57.20710382 USDT commissions. Funding was −13.75083324 USDT. This explains the difference between the Engine's 11.23% trade return and the **11.09% account return**. The account ended flat at 11,109.48396294 USDT. Engine maximum drawdown was 590.36 USDT (5.04%).

## Robustness and limitations

I screened 864 combinations of signal, market, lookback and exit on 2022–2025. I ranked survivors by their weakest year after increasing execution costs and removing the best trade. Eight finalists were checked on January–November 2026, so that period also influenced selection. April–December 2021 was a separate backward check and lost money. These are exploratory historical results with selection bias.

```sh
for year in 2021 2022 2023 2024 2026; do
  dotnet run --file "$d/Fetch.cs" -c Release -- "$d/obj/$year" "$year"
done
python3 "$d/verify.py" 2021 2022 2023 2024 2025 2026 continuous
```

Each row starts at 10,000 USDT. The continuous run carries positions, balance and signal history across year boundaries. Returns are cumulative. Drawdown here includes cumulative funding added to the Engine's sampled equity. Intrabar losses can be larger. The stress column charges each fill another commission and one extra adverse tick, then removes the most profitable remaining trade. It holds observed sizes and times fixed.

| UTC period | Trades | Net return | Max drawdown | Stressed return |
| --- | ---: | ---: | ---: | ---: |
| Apr–Dec 2021 | 21 | −1.46% | 3.66% | −3.10% |
| 2022 | 31 | 2.64% | 4.25% | 0.55% |
| 2023 | 36 | 8.68% | 5.27% | 1.92% |
| 2024 | 34 | 12.35% | 4.18% | 6.20% |
| 2025 | 32 | 11.09% | 5.04% | 5.65% |
| Jan–Nov 2026 | 33 | 11.27% | 2.68% | 7.27% |
| Apr 2021–Nov 2026 continuous | 189 | 57.79% | 5.92% | 46.88% |

`Check.cs` exercises the signal boundaries with synthetic bars. `verify.py` validates the catalogs and repeats each replay, ignoring only three wall-clock fields. It reconciles positions, commissions and funding, compares 2025 against the submitted report and checks trade direction, entry and exit bar indices and net P&L against an independent decimal calculation. The expected hashes cover one UTF-8 line per trade in the form `entryIndex,exitIndex,side\n`, with zero-based indices and side 1 or −1.

## Input fingerprints

```sh
for year in 2021 2022 2023 2024 2025 2026; do
  sha256sum "$d/obj/$year"/bars/*/segments/*.parquet "$d/obj/$year"/funding/*/segments/*.parquet "$d/obj/$year"/instruments/*.json
done
```

SHA-256 of the instrument JSON in every catalog is `4357cdaa1e9532e593773acd9bcd284f5c418f7fe92e7619420bdb74842c55e5`.

```text
Year  Bars                                                              Funding
2021  781704336a6b9d7fd3b814fe26f13c640c5755cdb697dee1a178be30674008e3  937702099ab6603c013ba110f256492c3280f29fdaf8a7ec2b1a0b78d3d205b8
2022  ff59351b5017e7127231ca8a75fad6a2027ab85d521b9e23acf8f140783d03d6  0c610f62d1d8f92052fb3175cba3a02c8c70e4d0254029a58f1e4ea9a0c30bad
2023  2931f5c0611a525121e7f1710946109a47b97e7efa9957ae516c0357e6d3d8de  8d8f434769606a02c468f71dcb84ab39adacf3d2d50856bbb08d73d4fcd3e30f
2024  a3bbf2b1a1e0dd9bf99747e34d75d2fe9e5ee1161809d192256828023825bf4b  238cf3051f8f05ca7533301b7a7318d1813381a5dc4f698d07677292a1be0e75
2025  2381754ec9c9512fdb5718fda30626a000cb47cf57741c7a9ac91bc47176dc95  d08e0ef4c21c7c1a1191922fcdfe34e28febe32716c975cf5d61d4791a10c788
2026  ec603ecd5c11b7dbd2ebf7f04fc394254c0833e8f2fedd64a72df08538fdfc91  cbe5739e33eaa8c7fff71059f39d3c165463ffbdd340baa04ef2fa5184d7972a
```
