# BTC full-lifecycle regime machine

**Binance spot BTCUSDT · 4h · 2024–2025 UTC · Document v2.0 · long only**

The [document](strategy.json) tests a change in participation. A pullback must trade less BTC than the same four-hour slot yesterday. A recovery must trade more, regain the previous high and arrive within four bars. Matching the UTC slot makes the volume comparison less sensitive to predictable intraday patterns.

The [backtest](backtest.json) needs no plugin. **100,000 USDT became 101,213.62231172 USDT**, a 1.21362231172% gain over two years after **1,394.67170048 USDT** of commissions. [result.json](result.json) contains the full Engine report. The fees exceeded the net gain.

| Check | Observed |
| --- | ---: |
| Orders / fills / closed positions | 148 / 130 / 48 |
| Open positions / faults / rejected orders | 0 / 0 / 0 |
| Winners / losers | 27 / 21 |
| Maximum drawdown | 2,445.69321446 USDT (2.421960% rounded) |
| Largest loss on a single position | −386.43905390 USDT |
| Gross executed value | 1,394,671.7005022 USDT |
| Net with another 1 bp charged on every fill, fixed trades | +1,074.15514167 USDT |

## Seven phases, one protected position

```mermaid
stateDiagram-v2
    [*] --> scan
    scan --> armed : Quiet pullback
    armed --> scan : Expired, invalid or rejected
    armed --> full : Buy filled
    full --> reduced : Sell 40% filled
    reduced --> runner : Sell half the remainder filled
    full --> review : Position closed
    reduced --> review : Position closed
    runner --> review : Position closed
    review --> scan : No loss
    review --> cooldown : Loss
    cooldown --> scan : Time and recovery gates clear
```

The graph has 44 nodes, 62 edges and 13 transition rules. Indicators, account gates, the order owner and `risk.exit` stay active across phases. Each phase owns only its local conditions and actions. A change takes effect after the current graph walk, so a newly armed setup cannot confirm on its own bar.

| Phase | What changes | Replay evidence |
| --- | --- | --- |
| Scan | Require the Aroon oscillator above 25 and the close above the midpoint of the **prior** 42-bar range. Arm on a lower close with less volume than six bars ago while flat and eligible. | 151 setups |
| Armed | A local timer allows four subsequent closes. The regime must still hold. Require a close above the preceding high, volume above six bars ago and RSI(9) strictly above 50. A fourth-bar fill takes precedence over expiry. | 48 filled, 103 expired or invalidated |
| Full | Keep the ATR stop active. Once a close reaches 0.75R, request a 40% reduction. Only the fill advances the phase. | 22 first reductions, 26 direct exits |
| Reduced | At 1.5R or better, sell half the remaining amount. Lot rounding can make the remaining fraction slightly different from 30% of the initial quantity. | 12 second reductions, 10 direct exits |
| Runner | Keep trailing. Close the remainder if the close falls below the preceding low while the stop manager is active. | 4 low-break closes, 8 protective or timed exits |
| Review | Read the native post-loss clock on the next frame, after the realized result of the whole position is known. | 27 returns to scan, 21 cooldowns |
| Cooldown | Require nine bars on the loss clock, an open daily gate and two consecutive RSI readings above 50 in this phase. | 21 recoveries |

The Aroon period counts **42 intervals**, using 43 observations including the current one and choosing the latest equal high or low. The independent range midpoint excludes the current observation. The slope of volume over six bars has the sign of the one-day change. A flat RSI seed reads 50 in [this Engine](../../../src/Bytex.Indicators/Oscillators.cs), so neutral momentum cannot satisfy the strict recovery condition.

## Sizing, exits and account limits

- **Before a buy** the graph computes a sizing stop at the close minus 1.8 × ATR(14). The market entry risks 0.35% of free cash over this estimated distance, capped to the smaller of 20,000 USDT and 20% of available cash. Ten entries hit a ceiling. The Engine floors to 0.00001 BTC. Commissions, gaps and slippage can increase realized risk.
- **Once filled** `risk.exit` places an entry-anchored stop 1.8 ATR below the fill. The rounded distance defines one R. At 1R the stop can tighten to 1.7 current ATR below the close. It never loosens. A time stop closes the remainder after 18 bars (72 hours). The report contains 30 stop fills, 14 time exits and 4 explicit runner closes. The trace recorded 59 trail changes and **34 protective-order resizes for 34 reductions**. A stop established from a close cannot catch an earlier low in that same bar.
- **Realized loss** is measured per UTC day by `risk.dailyLoss`. A loss of 300 USDT or more blocks entries. All 57 frames with that gate closed also had `risk.cooldown` active. There were no incremental exclusions attributable solely to the daily limit in this sample.
- **Account drawdown** is enforced in [backtest.json](backtest.json) by `engine.tradingRuntime.orderPolicy.limits`. Engine 1.0.3's [risk catalog](../../../src/Bytex.Documents/Catalog/Types/RiskNodes.cs) has no node type named `risk.drawdown`. The native [OrderPolicy](../../../src/Bytex.Core/Engines/OrderPolicy.cs) uses `maxDrawdown` of 10%, `drawdownBaseline` of `sinceHigh`, zero watch interval and `onLossLimit` of `flatten`. The policy monitors realized and open P&L and can cancel, flatten and bar additions. A host running the document alone must supply that policy separately.
- **Session boundary** is set before the replay. `sessionBars` counts primary closes from the start. At 4,386 the graph blocks fresh entries and requests a market close if still protected. The main run was already flat. When changing the calendar, set this parameter to the new number of bars.

## Controls and independent audit

[controls.py](controls.py) runs three diagnostic configurations against the same catalog.

| Change | Observation |
| --- | --- |
| End at 1 January 2025 00:00 UTC without changing the graph | 80 fills and 2,196 equity observations matched the first year of the complete replay. Net +685.73556812 USDT. |
| Override `sessionBars` to 60 while retaining the full data | The first trade opened on bar 59 and flattened on bar 60. Two fills and no re-entry. |
| Tighten the account drawdown threshold to 0.1% | A 109.60622650 USDT decline from the peak exceeded 100.02346695 USDT. The policy canceled the stop, sold 0.19835 BTC at 08:00 UTC on 11 January 2024, and denied 74 subsequent adds. Final net −95.28547155 USDT. |

[verify.py](verify.py) independently reconstructs the indicators, state machine, lot sizing, trail, partial exits, fees and wallet path from the bars. [Trace.cs](Trace.cs) is an optional .NET 10 file-based observer. It reads the unmodified JSON through the Engine provider and records decision events and bar frames to temporary files. It defines no trading logic. With that trace present, the audit also compares all 453 transition timestamps, all 4,386 phase and risk snapshots, and the stop amendments.

## What can go wrong

This is a single-market, two-year test. A same-slot volume comparison is noisy around holidays and volatile news. One unusual day can distort the next day's benchmark. An extended selloff can defeat a recency filter. There is no holdout claim.

The simulated cash account uses a 0.01 USDT tick, 5 USDT minimum, 10 bp maker and taker fees in USDT, OHLC paths, seed 103 and a 1% participation cap. All fills were takers. Ordinary market orders pay one adverse tick against the last price. Stops use native bar-path trigger pricing and can gap. There is no observed spread, queue or latency. One additional bp is a sensitivity test only. The cost of trading is large relative to this result, and the drawdown threshold cannot guarantee an execution price.

## Data

[download.py](download.py) pages [Binance public spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints) for the full 2024 and 2025 UTC years. It checks consecutive opens and exchange close times, adds 14,400,000 ms to the opening timestamp and retains the original OHLCV strings, ASCII with a header and CRLF. [import_bars.py](import_bars.py) checks the file digest before importing the 4,386 completed candles.

| Close-stamped input | SHA-256 |
| --- | --- |
| `binance-spot-BTCUSDT-4h-2024-2025.csv` | `c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0` |

## Reproduce from the repository root

Use BYTEX Engine **1.0.3** at [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) with this directory present, .NET 10 (tested with SDK 10.0.405), Python 3.11+ (standard library, assertions enabled) and Bash. Start without a local `catalog` or `reports`. The commands leave the downloaded inputs and first replay in a temporary directory.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
ex=examples/community/slx202-v2-full-lifecycle-regime-machine
tmp=$(mktemp -d)
run=v2-full-lifecycle-regime-machine
dotnet restore tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj
dotnet build src/Bytex.Cli --no-restore
python "$ex/download.py" "$tmp/inputs"
python "$ex/import_bars.py" "$tmp/inputs"
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$ex/strategy.json"
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$ex/strategy.json" --catalog ./catalog
replay() {
  dotnet run --project src/Bytex.Cli --no-restore -- backtest --config "$ex/backtest.json" --output ./reports
}
replay
mv "./reports/$run" "$tmp/first"
replay
for table in "$tmp/first"/*.csv; do
  cmp "$table" "./reports/$run/$(basename "$table")"
done
# Optional instrumentation for the independent phase-by-phase audit
dotnet run --file "$ex/Trace.cs" -- "$ex/backtest.json" "$tmp/inputs/frames.jsonl"
python "$ex/verify.py" "$tmp/inputs" "$tmp/first/result.json" "./reports/$run/result.json"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

[verify.py](verify.py) checks the saved report and compares every replay byte after excluding only the three wall-clock lines `runStarted`, `runFinished` and `elapsedSeconds`. [Engine timing](../../../src/Bytex.Backtest/BacktestEngine.cs) changes those values on every run. The two raw JSON files therefore differ. [result.json](result.json) is the untouched first report. All emitted CSV tables matched byte for byte. A reviewer on a different OS may see LF in place of Windows CRLF. The verifier reports this separately and still requires identical local replay bytes. The replay SHA-256 was `ba07f560b4c3af5a1250da5e65deae89ec16bc1a77d61a512a7fe9ef1e459697`.

For the three diagnostic runs, execute `python "$ex/controls.py" "$tmp/controls"` in the same shell. The tight drawdown log includes expected risk warnings and denials. Both standard document validations reported zero warnings.
