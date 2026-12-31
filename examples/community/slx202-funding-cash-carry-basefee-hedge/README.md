# ETH funding carry with base-asset fees

**Binance spot ETHUSDT and USD-M perpetual · hourly closes and eight-hour settlements · 2025 UTC**

A short perpetual earns positive funding. Can it pay for hedging, trading and adverse moves in the basis? The two flat wallets finished at **100,000.99550188 USDT** from 100,000 USDT. The gain of **0.99550188 USDT** is smaller than one extra basis point of execution cost. Nine entries provide little evidence of an edge.

[Strategy](CarryStrategy.cs) · [Catalog importer](Import.cs) · [Configuration](backtest.json) · [Engine report](result.json) · [Ledger audit](verify.py)

## Read the two ledgers together

| Reconciliation at fill prices | USDT |
| --- | ---: |
| Price P&L on net units before commissions | +14.0537878730 |
| Funding received | +199.46885322 |
| Funding paid | −3.03472784 |
| Perpetual trading commissions | −69.81040850 |
| 0.04360000 ETH of spot commission valued at each fill | −139.6820028730 |
| **Change in combined cash** | **+0.99550188** |

The Engine reports **+140.67750474 USDT** under `totalPnl` and **−0.0436 ETH** separately. Its USDT curve reflects the former. The ETH paid on buys reduces the units held and the ETH paid on sells reduces sale proceeds. Both wallets end with zero ETH exposure. Use the change in USDT balances to measure the outcome. Converting the ETH fees at their fill prices reconciles the two amounts within position-level rounding. Deducting these costs from ending cash a second time would understate the result.

| Check | Observed |
| --- | ---: |
| Fills / closed legs / open legs / faults | 54 / 18 / 0 / 0 |
| Funding payments / net funding | 440 / +196.43412538 USDT |
| Largest absolute delta after matching | 0.00000440 ETH |
| Engine USDT maximum drawdown | 26.08440373 USDT (0.026044% rounded) |
| Independently marked wallet drawdown | 71.22654423 USDT (0.071179% rounded) |
| Paired winners / losers | 4 / 5 |
| Worst completed pair | −22.45468600 USDT |

The audit tracks both signed positions against the last available closes at every bar or settlement. It values a linear swap by offsetting its signed marked value with the opposite cash flow at each fill. This reproduces account equity without adding the swap notional as capital. It checks every settlement quantity, price, rate and rounded payment. The Engine's per-leg win rate and single-currency Sharpe do not measure the paired wallet outcome.

## Position lifecycle

1. The strategy subscribes to both bar series and native `FundingRateUpdate` events. It waits for two matching hourly closes, then consumes a new settlement only if its publication time is strictly earlier. Exact-hour prints and prints a few milliseconds late first qualify at 01:00, 09:00 or 17:00 UTC. BYTEX settles the existing position before the strategy receives the rate. No trade can collect the print that triggered it.
2. Estimate simple annual carry as the mean of nine consecutive published rates × 1,095. Project the 34 bp round trip over 18 days, for a hurdle of 0.0034 × 365 / 18 (6.8944% yearly). The budget includes four taker fees and 1 bp per execution for friction. Require the estimate above the hurdle and all three most recent prints positive. The horizon is a break-even assumption. It does not force an 18-day holding period.
3. Allocate the smaller of 8,000 USDT and 20% of the smaller free USDT wallet. Divide by the higher close and floor to an even number of 0.1001 ETH buy lots. Require both estimated legs to clear 60 USDT. Buy spot first, then query the strategy's **actual signed position** and short the nearest 0.001 ETH. No entry commission is subtracted in the hedge code.
4. A lone negative print halves the position once. Exit on two negatives in three, a nonpositive three-print sum or a nonpositive nine-print mean. Each sale is followed by a new hedge calculation. Exposure is never restored during that holding period.
5. The strategy also unwinds on a missing hourly pair once closes resynchronize, a broken or stale funding history, absolute basis above 1%, hedge error above half a swap lot, short value above twice the leg budget, or the predeclared 31 December 12:00 UTC cutoff. A failed hedge requests a spot unwind. A refused sale keeps the matching hedge and retries on a subsequent synchronized close.

**First fill check.** At 17:00 UTC on 3 January, buying 2.2022 ETH at 3,584.29 cost 0.00220220 ETH in commission. [Position.Apply](../../../src/Bytex.Core/Model/Positions/Position.cs) reports 2.1999978 ETH. The resulting short is 2.200 ETH. Selling half later requires 1.0989 ETH plus a **new** 0.00109890 ETH sale fee. Buying 0.1001 and selling 0.0999 move inventory by exactly the same 0.09999990 ETH after their respective fees. This choice of lots avoids residual dust at both exits.

## What can go wrong and how fills are modeled

- Two ring-fenced 50,000 USDT accounts. `BINANCEUSDM` is an Engine alias for the margin book at 1× leverage, with a 10% initial floor, 5% maintenance and liquidation enabled. The spot book is cash. No collateral transfers or borrowing.
- The native `perContract` model charges 0.0008 / 0.001 ETH per ETH traded (maker / taker) on **both** sides. This is an explicit base-fee scenario. An exchange account might instead charge the sell commission in quote or a discount token. USD-M maker / taker rates are 2 / 5 bp in USDT. All 54 fills were takers.
- Synchronous fill-or-kill markets against hourly closes, 1% bar-volume cap, seed 103 and one adverse 0.01 USDT tick per fill. The audit checks this directly against closes (0.872 USDT in total) because the market orders have no limit-price slippage benchmark. Candles provide no measured spread, queue, latency or atomic hedge. A further 1 bp on 279,302.819873 USDT turnover, holding fills fixed, changes net P&L to **−26.93478011 USDT**.
- [Simulated funding](../../../src/Bytex.Backtest/SimulatedExchange.cs) uses the latest traded price. Exchange settlement marks, funding sign changes, capital costs and outages can change the result. Backtest only. The immediate inventory check assumes synchronous fills. A live implementation would need asynchronous recovery, explicit dust handling and independent venue risk controls.

## Inputs

[download.py](download.py) pages public [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints), [USD-M klines](https://developers.binance.com/docs/derivatives/usds-margined-futures/market-data/rest-api/Kline-Candlestick-Data) and [funding history](https://developers.binance.com/docs/derivatives/usds-margined-futures/market-data/rest-api/Get-Funding-Rate-History). No credentials. It checks the full UTC grid, preserves OHLCV and rate strings, advances candle open times by 3,600,000 ms and retains the exact exchange funding milliseconds. The ASCII CSVs use CRLF and a header. Both downloader and importer reject changed SHA-256 values. The plugin assembly doubles as an offline importer because the CLI's CSV command accepts bars, quotes and trades. [Import.cs](Import.cs) uses `MarketArchive.WriteFundingRatesAsync` directly.

| File | Rows | SHA-256 |
| --- | ---: | --- |
| `binance-spot-ETHUSDT-1h-2025.csv` | 8,760 | `7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d` |
| `binance-usdm-ETHUSDT-1h-2025.csv` | 8,760 | `c0085235ef12d28d8e4b93618c0666ea4e0b93f9e8ed320465a4e02dc467a782` |
| `binance-usdm-ETHUSDT-funding-2025.csv` | 1,095 | `52af7af2b4ef0d7cbadbbc237517a8f735c340a86d97b8adb1d52ff235aec514` |

## Reproduce from the repository root

Use BYTEX Engine **1.0.3** at [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) with this directory present, .NET 10 (tested with SDK 10.0.405), Python 3.11+ (standard library, assertions enabled) and Bash. Start without a local `catalog` or `reports`. The commands leave the downloaded inputs and first replay in a temporary directory.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
ex=examples/community/slx202-funding-cash-carry-basefee-hedge
tmp=$(mktemp -d)
run=funding-cash-carry-basefee-hedge
dotnet restore tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj
dotnet build src/Bytex.Cli --no-restore
dotnet build "$ex/Slx202FundingCarryBaseFee.csproj" -o "$tmp/plugin"
python "$ex/download.py" "$tmp/inputs"
dotnet "$tmp/plugin/Slx202FundingCarryBaseFee.dll" "$tmp/inputs" ./catalog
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

[verify.py](verify.py) checks the saved report and compares every replay byte after excluding only the three wall-clock lines `runStarted`, `runFinished` and `elapsedSeconds`. [Engine timing](../../../src/Bytex.Backtest/BacktestEngine.cs) changes those values on every run. The two raw JSON files therefore differ. [result.json](result.json) is the untouched first report. All emitted CSV tables matched byte for byte. The replay SHA-256 was `a67a798f2848f3dd075693dd70150a1000cf75ed735545663b92599be5470220`.

A reviewer on a different OS may see LF in place of Windows CRLF. The verifier reports this separately and still requires identical local replay bytes.

For a causality check, repeat with only `end` set to `1751328000000000000` (1 July 2025 at 00:00 UTC). All 18 fills, 203 funding payments, 4,513 USDT marks and 4,446 ETH marks through that timestamp matched the full run.
