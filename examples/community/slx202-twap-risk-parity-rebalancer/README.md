# TWAP risk-parity rebalancer

**Binance spot · BTC, ETH, SOL and LINK against USDT · four-hour bars · 2024–2025 UTC**

The portfolio targets a quarter of forecast variance per asset. Once a week it decides which differences from target justify trading. Each instruction goes to BYTEX's native [TwapSchedule](../../../src/Bytex.Core/Trading/TwapSchedule.cs), including the final liquidation. This makes it possible to test two questions separately. How much trading does a tolerance band save? What price does the portfolio get by waiting between slices?

[Portfolio](RiskParityStrategy.cs) · [Risk solver](RiskBudget.cs) · [Configuration](backtest.json) · [Engine report](result.json) · [Audit](verify.py) · [Controls](controls.py)

## Results

The submitted run grew **100,000 USDT to 139,171.92629492 USDT** after 531.53210148 USDT in commissions. The 39.17192629492% return covers the full two years. Maximum drawdown was **32,613.96134376 USDT** (19.266478% rounded). All four net positions closed. There were zero strategy or schedule faults. Four long positions in a rising market make a poor sample for win-rate inference.

| Execution check | Measured |
| --- | ---: |
| Synchronized closes / weekly reviews | 4,386 / 100 |
| TWAP parents / child orders | 192 / 768 |
| Filled children / submitted children | 768 / 768 (100%) |
| Aggregate filled quantity / requested quantity, each parent | 100% |
| Gross executed turnover, both buys and sells | 531,532.1014512 USDT |
| Arrival notional | 531,120.8588346 USDT |
| Signed arrival shortfall before fees | −1,148.1916412 USDT (−21.618274 bp) |
| Adverse tick component / price movement while waiting | +14.5295176 / −1,162.7211588 USDT |
| Signed shortfall including commission | −616.65953972 USDT |

**How to read the report.** The 960 order rows include 192 parent instructions that remain `initialized` with no direct fills. Parent notional and quote commission summarize their children. Only the `-E1` through `-E4` child ids reached the venue. Sum the 768 fills once. For each fill, shortfall equals quantity × (execution price − parent's arrival close) × side, with buys positive and sells negative. Divide the sum by total quantity valued at each parent arrival to get the rate. Negative cost here means favorable price movement while waiting outweighed the tick penalty.

## Controlled comparisons

[controls.py](controls.py) replays the other three configurations through the same Engine, with the same dates, estimator, seed and costs. A one-child parent executes immediately. The zero band still observes an 80 USDT economic minimum. Numbers below are rounded.

| Children | Band (% of NAV) | Fills | Turnover (USDT) | Fees (USDT) | Ending USDT | Max DD |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **4** | **0.75%** | **768** | **531,532.10** | **531.53** | **139,171.93** | **19.27%** |
| 4 | 0% | 1,564 | 604,926.39 | 604.93 | 139,569.28 | 19.24% |
| 1 | 0.75% | 192 | 530,108.18 | 530.11 | 138,048.26 | 19.26% |
| 1 | 0% | 389 | 602,166.29 | 602.17 | 138,230.23 | 19.24% |

With four children, the **band saved 12.132764% of turnover** and 73.39 USDT in commissions. The banded account still finished 397.36 USDT behind the unbanded one. With the band held fixed, slicing increased turnover by 1,423.92 USDT and improved final wealth by 1,123.66 USDT. Execution changes future holdings and cash, so these portfolio differences can diverge from fixed-parent arrival shortfall. No price-impact savings are assumed.

## Construction and execution

1. Wait for four completed bars with the same close timestamp. Ignore duplicates. A missing interval resets the warm-up of 180 consecutive four-hour simple return vectors (30 days). Request liquidation on the first synchronized close with no active TWAP and retry any remainder during warm-up. An existing schedule keeps its original timers, so a child can trade against a stale close during a gap.
2. On Monday at 00:00 UTC, form the sample covariance matrix `C` from the latest 180 returns, including the just-closed bar. Multiply off-diagonal terms by 0.8 and floor variances at 1e−8. A coordinate solver finds positive `x` with `x[i] × (C x)[i] = 0.25` for each asset. It checks all four residuals after every sweep. Including correlations can change which asset receives the largest allocation even at identical volatility.
3. At convergence `xᵀ C x = 1`. Multiply by the smaller of `0.20 / sqrt(6 × 365)` and `0.65 / sum(x)`. This targets 20% annualized volatility, with at most 65% gross target exposure and the rest in cash. The actual weekly gross targets ranged from 24.50% to 58.82%. Daily close-to-close volatility annualized over the full sample was **22.76%**. Both the forecast and the target risk shares can drift after implementation.
4. Skip any absolute trade smaller than the larger of 80 USDT and 0.75% of marked NAV. Sell instructions come first. Limit combined purchases to 95% of current free cash, ignoring expected sale proceeds. Floor to native lots and skip scaled parents below 40 USDT. There is no momentum filter or short selling.
5. [INeedsOrderSchedules](../../../src/Bytex.Core/Trading/OrderSchedule.cs) registers the built-in schedule. Every market parent carries the `TWAP` id, a 16:00:04 horizon and a 04:00:01 interval. [Engine timers](../../../src/Bytex.Backtest/BacktestEngine.cs) run before bars at the same timestamp. The extra second places each deferred child after a new close. The four offsets are 0, 4h+1s, 8h+2s and 12h+3s. The timer sees the most recent completed bar. No interpolation between closes is used.
6. The first allocation is 5 February 2024. No new allocation occurs within 24 hours of the predetermined 31 December 2025 00:00 UTC wind-down. Submit four final sell parents then, retrying any remainder after the schedule horizon. The last child filled at 12:00:03 UTC.

## What can go wrong

- A long-only crypto basket can behave like one concentrated market bet during a correlated selloff. The 65% cap applies at target calculation and provides no guaranteed drawdown floor.
- The cash simulation uses 10 bp maker and taker fees in USDT, seed 103, a 1% bar-volume cap and a one-tick adverse market fill. All executions were takers, with no size-bound fills. The verifier checks each fill against its local completed close. There are no historical bid/ask spreads, order-book queues or intrabar market impact in this input. The one-second offsets are clock ordering, with four-hour price resolution.
- The same sample supplied the controls. Favorable moves while waiting may reverse. Four-hour liquidity and a 100% fill rate cannot establish live execution quality. This plugin is scoped to a dedicated backtest.

## Data and verification

[download.py](download.py) pages the public [Binance spot kline endpoint](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints) for the UTC interval from 1 January 2024 through 31 December 2025. It checks every opening and closing timestamp and writes 4,386 rows per symbol with the original OHLCV strings, ASCII, CRLF and a header. Adding 14,400,000 ms to each open timestamps the bar at its exclusive close. [import_bars.py](import_bars.py) verifies the hashes and fixes price ticks at 0.01 / 0.01 / 0.01 / 0.001 USDT and size increments at 0.00001 / 0.0001 / 0.001 / 0.01 respectively, with a 5 USDT minimum.

| Close-stamped input | SHA-256 |
| --- | --- |
| `binance-spot-BTCUSDT-4h-2024-2025.csv` | `c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0` |
| `binance-spot-ETHUSDT-4h-2024-2025.csv` | `f07f8062b407b988d1bf75ff5f5faa70e471598193d6834d8b316f38932317a5` |
| `binance-spot-SOLUSDT-4h-2024-2025.csv` | `da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54` |
| `binance-spot-LINKUSDT-4h-2024-2025.csv` | `e57822fe3b52f03bcfcec267c0ea9dc95101da4cf5d0f33bf6ab865b55fa03fb` |

## Reproduce from the repository root

Use BYTEX Engine **1.0.3** at [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) with this directory present, .NET 10 (tested with SDK 10.0.405), Python 3.11+ (standard library, assertions enabled) and Bash. Start without a local `catalog` or `reports`. The commands leave the downloaded inputs and first replay in a temporary directory.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
ex=examples/community/slx202-twap-risk-parity-rebalancer
tmp=$(mktemp -d)
run=twap-risk-parity-rebalancer
dotnet restore tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj
dotnet build src/Bytex.Cli --no-restore
dotnet build "$ex/Slx202TwapRiskParity.csproj" -o "$tmp/plugin"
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

[verify.py](verify.py) checks the saved report and compares every replay byte after excluding only the three wall-clock lines `runStarted`, `runFinished` and `elapsedSeconds`. [Engine timing](../../../src/Bytex.Backtest/BacktestEngine.cs) changes those values on every run. The two raw JSON files therefore differ. [result.json](result.json) is the untouched first report. All emitted CSV tables matched byte for byte. A reviewer on a different OS may see LF in place of Windows CRLF. The verifier reports this separately and still requires identical local replay bytes. The replay SHA-256 was `a87f710f411d1f525b2bf8d4827b4f9d2ac9e8c7fa5c80951c379db5ec89b188`.

In the same shell, reproduce the three controls with `python "$ex/controls.py" "$tmp/plugin" "$tmp/controls"`. The audit independently solves the budgets in decimal arithmetic, reconstructs every weekly instruction and validates slice times, lot conservation, tick penalties and final cash. A separate run ending at `1735689600000000000` (1 January 2025 00:00 UTC) preserved all 416 earlier fills and 2,196 USDT equity points.
