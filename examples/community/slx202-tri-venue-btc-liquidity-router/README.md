# Three-venue BTC liquidity router

**Binance BTCUSDT · OKX BTC-USDT · Bybit BTCUSDT · spot · four-hour closes · 2024–2025 UTC**

Can a desk move inventory toward the cheaper venue and pay for the transfer risk with two passive fills? This single [strategy](RouterStrategy.cs) owns three separate cash accounts in one [backtest](backtest.json). It buys BTC before offering any for sale. It never transfers coins or collateral between venues.

**The router lagged a matched inventory control by 155.91401980 USDT.** The portfolio gained 5,897.93211065 USDT, while holding the same starting BTC and selling it at the same cutoff gained 6,053.84613045 USDT. Most of the portfolio gain came from owning BTC. A filled bid without the matching ask can be expensive to repair.

## Where the difference came from

| Outcome | Count | Net cash flow (USDT) |
| --- | ---: | ---: |
| Both maker orders filled in the next bar | 114 | +55.00508610 |
| One leg filled, then a maker repaired the exposure | 56 | −177.08027980 |
| One leg filled, passive repair missed, taker repaired | 6 | −34.12648815 |
| **All completed routing cycles** | **176** | **−156.20168185** |
| Different local inventory allocation at final sale versus holding | | +0.28766205 |
| **Routing minus holding** | | **−155.91401980** |

Both portfolios sold 0.135 BTC at the same cutoff. The router sold 0.020 BTC on Binance, 0.065 on OKX and 0.050 on Bybit. The hold control sold 0.045 on each venue. At the local fill prices after fees, that difference in allocation explains the +0.28766205 USDT above.

[verify.py](verify.py) groups orders by submission timestamp, matches each one-sided fill to its subsequent repair and sums signed quote flows after fees. It also checks local balances, order lifetimes, pair eligibility and the terminal accounts. For instance, the worst maker-repaired cycle lost **15.81608840 USDT**. Each single-leg fill carried one 0.005 BTC clip of excess or deficient exposure for one more reported bar. The actual intrabar duration is unknown.

| Venue | All fills (share) | Maker / taker | Maker fee (USDT) | Taker fee (USDT) | Final USDT |
| --- | ---: | ---: | ---: | ---: | ---: |
| Binance | 105 (29.33%) | 99 / 6 | 41.15143685 | 5.37716900 | 32,031.24754415 |
| OKX | 144 (40.22%) | 141 / 3 | 46.46906080 | 8.02439700 | 31,183.64054220 |
| Bybit | 109 (30.45%) | 106 / 3 | 44.40404070 | 6.97383500 | 32,683.04402430 |

The [original Engine report](result.json) starts with 30,000 USDT on each venue and ends with **95,897.93211065 USDT** in aggregate, after **152.39993935 USDT** of trading commissions. Maximum drawdown was 5,837.86680515 USDT (5.784217% rounded). Of 426 orders, 358 filled and 68 were canceled. All three net positions closed with no faults or liquidations. The three winning position rows cover long-lived venue inventories. The table above is the more relevant unit for judging routing decisions.

## From a dislocation to a pair

1. Wait for all three closed bars with the same timestamp. Ignore duplicates. Let `M` be the median of the three closes. [VenuePanel](VenuePanel.cs) stores the **previous 42** frames. Pause new pairs when the current median is over 8% away from the median of those 42 medians. On a missing interval, stop and unwind at the first resynchronized close.
2. After warm-up, buy 0.045 BTC at market on each venue on 8 January 2024 at 04:00 UTC. This 0.135 BTC core is the same in the hold control. Its entry and liquidation pay taker costs.
3. Evaluate each ordered pair where the cheaper close is at or below `M` and the dearer one at or above `M`, with strictly different prices. The middle venue can compete on either side. For buyer venue `i` and seller venue `j`, compute `10,000 × [Pj(1−fj) − Pi(1+fi)] / M`, using their maker rates. Subtract the mean of that same pair's previous 42 values and divide by the larger of 0.75 bp and its sample standard deviation. Require a z-score of at least 2.5.
4. A large positive z-score can still correspond to a negative net spread. The median raw high-to-low close dispersion was just **0.945391 bp**. Separately require **at least 6 bp after both commissions at proposed limits**. Shade each local close outward by its maker fee plus a cushion. This cushion is one tenth of the median absolute return between consecutive prior medians, bounded to 2–8 bp. Round bids down and asks up. The additional quoted distance has value only if both sides trade.
5. Select the feasible pair maximizing quoted net bp × z-score. Break ties by favoring more BTC at the seller relative to the buyer, then fixed venue order. Place one PostOnly buy and one PostOnly sell, each for 0.005 BTC. Neither leg requires proceeds from the other. Cancel remainders after both local paths and the third venue have completed their next bar.
6. Suspend new pairs whenever total BTC differs from 0.135. Restore the difference at the venue with the best affordable fee-adjusted price, including the third venue. First try one bar at a 3 bp passive offset. Cross on the following decision if still unmatched. Never assume fills on an unexecuted leg.

## Inventory and execution limits

- Before routing, check actual strategy positions and free local balances. Maintain **0.015–0.075 BTC** per venue after seeding and at least **18,000 USDT** free when bidding. The largest observed stocks were 0.060, 0.070 and 0.075 BTC respectively, and the lowest free balance was 24,819.74473790 USDT. If no venue can repair the mismatch or it exceeds a clip, stop and sell held inventory. On 31 December 2025 at 00:00 UTC, cancel remainders and flatten each account locally.
- Assumed USDT maker / taker costs are 10 / 10 bp on Binance, 8 / 10 bp on OKX and 10 / 10 bp on Bybit. Quote ticks are 0.01 / 0.1 / 0.01 USDT, and size increments 0.00001 / 0.00000001 / 0.000001 BTC. All orders clear the 5 USDT minimum. This experiment fixes the rates and lot grid across both years.
- OHLC paths, 1% participation cap, 25% fill probability on an exact touch and a one-tick adverse market fill. Seeds 103 / 104 / 105 respectively. All 346 filled limits were makers. The 12 takers consist of six boundary trades and six repairs. No volume cap bound a fill.

## What can go wrong

Four-hour last trades are a weak substitute for simultaneous executable quotes. Intrabar sequencing, queue priority, live latency, transfer constraints, stale feeds and market impact can all change the outcome. The simulator processes each venue's own path independently. The two orders have no atomicity guarantee. A simultaneous end timestamp does not imply simultaneous execution. Missing a full stream can prevent the next synchronized decision. A production implementation would need independent stale-feed timers and reconciliation.

[controls.py](controls.py) performs three additional runs. The hold portfolio filled six orders, paid 17.82161955 USDT and ended at 96,053.84613045 USDT. Reversing feed order preserved all fills after sorting simultaneous events and all equity points. Setting exact-touch fill probability to zero produced the same 358 fills by count and the same ending balance. This stress still assumes trade-through execution. A separate cutoff on 1 January 2025 at 00:00 UTC (`end` = `1735689600000000000`) reproduced all 189 earlier fills and 2,196 USDT marks.

## Three public feeds

[download.py](download.py) pages [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints), [OKX history candles](https://www.okx.com/docs-v5/en/#order-book-trading-market-data-get-candlesticks-history) and [Bybit V5 spot klines](https://bybit-exchange.github.io/docs/v5/market/kline). Each has 4,386 bars from 1 January 2024 through 31 December 2025 UTC. The script checks every interval, requires confirmed OKX rows and adds 14,400,000 ms to the opening timestamp. CSV uses the exchange OHLCV strings, header, ASCII and CRLF. [import_bars.py](import_bars.py) verifies the hashes before using the Engine CLI.

| Input | SHA-256 |
| --- | --- |
| `binance-spot-BTCUSDT-4h-2024-2025.csv` | `c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0` |
| `okx-spot-BTC-USDT-4h-2024-2025.csv` | `9f9330efa3ddf13ae6ac0a96e6de9de8f4d82e38ae81b4dea25e22368a6aafe6` |
| `bybit-spot-BTCUSDT-4h-2024-2025.csv` | `e35442ac089526e321c3da9cfa83f0903844b59678a46c336014de8422e6e66b` |

## Reproduce from the repository root

Use BYTEX Engine **1.0.3** at [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) with this directory present, .NET 10 (tested with SDK 10.0.405), Python 3.11+ (standard library, assertions enabled) and Bash. Start without a local `catalog` or `reports`. The commands leave the downloaded inputs and first replay in a temporary directory.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
ex=examples/community/slx202-tri-venue-btc-liquidity-router
tmp=$(mktemp -d)
run=tri-venue-btc-liquidity-router
dotnet restore tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj
dotnet build src/Bytex.Cli --no-restore
dotnet build "$ex/Slx202TriVenueBtcRouter.csproj" -o "$tmp/plugin"
python "$ex/download.py" "$tmp/inputs"
python "$ex/import_bars.py" "$tmp/inputs"
replay() {
  dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugin" backtest --config "$ex/backtest.json" --output ./reports
}
replay
mv "./reports/$run" "$tmp/first"
replay
for table in "$tmp/first"/*.csv; do
  cmp "$table" "./reports/$run/$(basename "$table")"
done
python "$ex/verify.py" "$tmp/inputs" "$tmp/first/result.json" "./reports/$run/result.json"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

[verify.py](verify.py) checks the saved report and compares every replay byte after excluding only the three wall-clock lines `runStarted`, `runFinished` and `elapsedSeconds`. [Engine timing](../../../src/Bytex.Backtest/BacktestEngine.cs) changes those values on every run. The two raw JSON files therefore differ. [result.json](result.json) is the untouched first report. All emitted CSV tables matched byte for byte. A reviewer on a different OS may see LF in place of Windows CRLF. The verifier reports this separately and still requires identical local replay bytes. The replay SHA-256 was `917044f0251ee70c1a393ebe312f5985c7bc850910268b1d437ca4845de78576`.

Reproduce the additional controls in the same shell with `python "$ex/controls.py" "$tmp/plugin" "$tmp/controls"`.
