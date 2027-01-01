# XRP range density reversal

This C# strategy trades the Bybit XRPUSDT linear perpetual on four-hour last-price bars. The idea is to catch short reversals that attract unusually high volume even after accounting for the size of the price move. A large candle on ordinary volume fails the filter.

## Signal and risk

1. Compute true range as the distance from the higher of the high and previous close to the lower of the low and previous close. Wait for 18 completed true ranges before evaluating a signal.
2. After a falling close, go long if the next close clears the previous high. After a rising close, go short if the next close falls below the previous low. A flat previous move or a touch does not qualify.
3. Require the signal's true range to exceed the median of the prior 12 ranges. Its volume per unit of true range must also beat at least nine of the prior 12 values. Compare by cross multiplication, counting only strict wins. For example, volume 16 on range 3 beats volume 10 on range 2. Volume 15 on range 3 ties and earns no vote.
4. Fix a stop and a target on opposite sides of the signal close, each at 1.5 times the mean of the last 18 true ranges including the signal. Size for 0.5% of the USDT balance at that distance, cap entry notional at 50% of the balance and round down to the lot step.
5. Exit at the first close at or beyond either level or after six bars (24 hours). Use market orders and hold at most one position. A gap in bar timestamps triggers an exit and a fresh warm-up. Ignore stale bars and revisions. Flatten one bar before the end. Close-only exits, gaps and costs can push losses beyond the sizing budget.

## Reproduce the submitted run

Run from the repository root on Linux with .NET 10 and Python 3.11+ (standard library). Engine revision `a0e400c3438e29dd0839bca6b081491c097606b2`. The fetcher uses the public Bybit V5 linear kline and funding history endpoints, validates each timestamp and publishes only complete catalogs. Skip the fetch step for an existing catalog.

```sh
d=examples/community/astrorehan-xrp-range-density
dotnet build src/Bytex.Cli -c Release
dotnet build "$d" -c Release
dotnet run --file "$d/Check.cs" -c Release
dotnet run --file "$d/Fetch.cs" -c Release -- "$d/obj/2025" 2025
cli=src/Bytex.Cli/bin/Release/net10.0/bytex
"$cli" --plugins "$d/bin/Release/net10.0" backtest --config "$d/backtest.json" --output "$d/obj/base"
python3 "$d/verify.py" 2025
```

The submitted `result.json` is the CLI output from `obj/base/xrp-range-density-2025/`. The 2025 UTC replay begins at midnight on January 1 and includes events through midnight on January 1, 2026. It uses 2,190 bar closes and 1,095 funding updates. The account starts with 10,000 USDT at 1x leverage with netting. Fills use the OHLC path, 1% bar volume share, 100 ms latency, slippage probability 1 and seed 42. Contract assumptions are a 0.0001 USDT tick, 0.1 XRP quantity step, 5 USDT minimum notional and 0.02% maker / 0.055% taker fees throughout. Historical venue rules may differ.

- 98 taker fills closed 49 trades (25 wins, 24 losses). The account finished flat.
- Trading P&L of 855.70818134 USDT already includes 88.02319866 USDT commissions. Funding of −15.93068707 USDT brings the final balance to **10,839.77749427 USDT**. This explains the Engine's 8.56% trade return and the account's 8.40% net return.
- Engine maximum drawdown was 188.09 USDT (1.82%). The sampled curve with funding included shows 1.83%.
- Keep bars before funding at shared timestamps. Processing funding first prices settlements at the preceding close and changes subsequent sizing. That control run ends at 10,838.38945713 USDT with identical fill times, sides and prices.

## Additional checks

```sh
for year in 2021 2022 2023 2024 2026; do
  dotnet run --file "$d/Fetch.cs" -c Release -- "$d/obj/$year" "$year"
done
python3 "$d/verify.py" 2021 2022 2023 2024 2025 2026 continuous
```

`Check.cs` exercises both directions, the warm-up, gaps in price, strict thresholds and ties. `verify.py` checks each catalog and compares two runs after removing only the three wall-clock timing fields. It reconciles positions, fills, commissions and funding and checks the six-bar deadline. An independent decimal simulation provided the expected P&L and SHA-256 hashes of UTF-8 lines `entryIndex,exitIndex,side\n` with zero-based bar indices and side 1 or −1.

Each row starts at 10,000 USDT. The continuous run carries positions, sizing and history across years. Returns are cumulative. Drawdown uses sampled equity plus cumulative funding, so intrabar losses can be larger. The stress test charges another commission and an additional adverse tick per fill, then drops the largest winning trade after those costs. Times and quantities stay fixed.

| UTC period | Trades | Net return | Max drawdown | Stressed return |
| --- | ---: | ---: | ---: | ---: |
| Jul–Dec 2021 | 11 | −0.10% | 1.15% | −0.88% |
| 2022 | 42 | 5.92% | 1.80% | 3.37% |
| 2023 | 43 | 2.36% | 1.62% | −1.14% |
| 2024 | 43 | 2.47% | 1.76% | 0.30% |
| 2025 | 49 | 8.40% | 1.83% | 4.79% |
| Jan–Nov 2026 | 36 | 3.51% | 2.43% | 0.11% |
| Jul 2021–Nov 2026 continuous | 225 | 27.32% | 2.43% | 18.20% |

## Selection limits

I screened 5,616 combinations across three rounds on 2022–2025 (104 signal variants, six markets, three lookbacks and three exits). I checked 12 finalists per round on January–November 2026 and inspected nearby lookbacks and shorter 2021 histories for selected candidates. These choices introduce selection bias. I selected XRP for relatively small drawdowns and positive results after extra costs in each period from 2022 onward.

The July–December 2021 replay lost money. In 2023 the best trade accounted for 229.66 USDT out of 235.88 USDT net profit. Removing it and increasing costs together pushed that year into a loss. The 2026 stressed result also leaves little margin.

## Input fingerprints

```sh
for year in 2021 2022 2023 2024 2025 2026; do
  sha256sum "$d/obj/$year"/bars/*/segments/*.parquet "$d/obj/$year"/funding/*/segments/*.parquet "$d/obj/$year"/instruments/*.json
done
```

SHA-256 of the instrument JSON in every catalog is `acffba044712a419e0e6be09fecfd096ae892f09301dcb542f8a72c204beb01b`.

```text
Year  Bars                                                              Funding
2021  63566946239c1f975f129f9b65b754309f7ffc4cf2ddd019c2a1a399af22f709  0336b6fa8714fb2fec801aac4c22508dd5bcddace5f5b2159f89f1d1dcbb97f3
2022  0c3ab12dfcaa60108a1d5b2a6dff2f788d97a423feeb540065776a0d59092f6b  983b06cd4d7a85deea6c9682d7348427a5e437732bb5949389c9a6a93e440d9b
2023  279437fd044e33bdf74f5378e776ab905149daa9d6ddf089dfba2d7aaa100209  39865b12ca38169d180db2e9c01d17e4301f1670a2e16a2e4599f86a972deabd
2024  9aed3214d886ded86071b2e83c34d6ab107d9ef568cb846bc3fe3e6740d0dc2b  71da28492696f81cdf3f175c1d754c355d893b019328ad7cfa125324ea88e576
2025  279527bea0075819cc07678cc2b6e9679dd1ae0605398610d500dfff3848fd38  1faea5ff9bf9969ea5f9453d4d9c5f4958051b68a320924deb8926ed7cb688ba
2026  c4b19e573b08ac9650b83fd7c7e3d836567a04892172a58fcccd262597568f61  bb64cbafb730c092a01fd7d86107bf8fa82c863880e741b390a3647ebf3e06be
```
