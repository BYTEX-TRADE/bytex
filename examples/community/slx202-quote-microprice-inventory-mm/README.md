# QuoteTick microprice and inventory market maker

**Synthetic ETHUSDT linear swap · L1 quotes only · one hour at one observation per second**

The [strategy](MicropriceMaker.cs) posts two-sided maker quotes around a size-weighted price. Holding a long shifts both quotes down, making it easier to sell and harder to buy more. A short does the reverse. The experiment asks whether the inventory control pays for its extra trading when the simulated venue fills a maker on an adverse move.

**It lost 8.58896760 USDT.** Starting with 10,000 USDT, the [saved replay](result.json) finished flat at 9,991.41103240 USDT. Before commissions, trading lost 3.49800000 USDT. Commissions added 5.09096760 USDT of cost. The other four generated sessions also lost money. This is a test of execution and risk controls on a synthetic process. It supplies no evidence of profitability on an exchange.

## What the Engine did

| Check | Published run |
| --- | ---: |
| QuoteTick observations / candles | 3,600 / 0 |
| PostOnly limits filled / canceled | 81 / 696 |
| Final taker sales | 1 × 0.200 ETH |
| Closed positions / open positions / faults | 35 / 0 / 0 |
| Peak absolute inventory / hard limit | 0.400 / 0.600 ETH |
| Gross traded value | 49,112.65800 USDT |
| Maximum drawdown | 8.58896760 USDT (0.085889676%) |
| Frames with both quotes live | 3,312 |
| Shock observations / limits canceled on shocks | 53 / 59 |

**Why the loss?** At each maker fill, measure the signed difference between a future midpoint and the execution price, positive for a favorable move. Multiply by +1 for a buy and −1 for a sell. Across all 81 makers, mean markout was **−0.389444 USDT per ETH** at the fill snapshot and **−0.294321** five seconds later, before fees. A quote moving through a resting order selects the side of the book losing money at that instant. A shock can fill an old order before the strategy gets a chance to withdraw it.

## Quote and risk rules

1. Subscribe only to `QuoteTick`. The first 60 observations warm an exponentially weighted second moment of midpoint changes, `v = 0.96 × v_previous + 0.04 × Δmid²`. Prices are in USDT per ETH. No bar builder, future return or generator state enters the strategy.
2. The microprice is `(ask × bidSize + bid × askSize) / (bidSize + askSize)`. Start at `mid + 1.5 × (microprice − mid)`. Apply the Avellaneda–Stoikov inventory adjustment `−γ × σ² × q`, using signed ETH inventory, γ = 0.5 and a 20-second variance proxy `σ² = 20v`. This borrows the reservation-price adjustment. It does not estimate a fill-intensity curve.
3. Set the half-width to half the observed spread plus one maker fee at mid plus `0.6 × sqrt(v)`. Round away from the center, keeping the bid at or below the current best bid and the offer at or above the current best ask. A 0.200 ETH limit on each side must fit the ±0.600 ETH cap even if only that order fills.
4. Cancel and replace a resting order after 12 seconds or when its target moves by at least the larger of 0.25 USDT and 90% of the new half-width. A cancellation must finish before replacement. Invalid depth, nonpositive spread, spread over 0.35 USDT, absolute queue imbalance over 80% or a move exceeding four **prior** standard deviations (0.06 USDT sigma floor) pulls quotes and pauses for five seconds.
5. Mark signed linear trade flows plus inventory at the executable bid for longs and ask for shorts, less paid commissions. Track the high-water mark from zero P&L. A 100 USDT decline, broken inventory limit, feed gap over two seconds or the fixed 00:59:45 UTC cutoff latches the strategy off. Cancel outstanding limits, send a reduce-only market exit and retry if needed. A stop threshold can be exceeded during execution. Fifteen session observations remain for cleanup.

[backtest.json](backtest.json) uses a 1× margin account, 10% initial floor, 5% maintenance and liquidation enabled. Size and price steps are 0.001 ETH and 0.01 USDT. Maker / taker fees are 1 / 4 bp in USDT. Available-size matching, 25% fill probability at an exact touch, seed 103 and one adverse tick for a market order. There are no funding events during this generated hour.

## Controlled changes

Every row below is an additional Engine replay. Controls change one parameter at a time. Extra seeds use the submitted strategy unchanged. These runs do not replace the main configuration.

| Change | Fills | Peak ETH | Net USDT |
| --- | ---: | ---: | ---: |
| Submitted seed 1032025 | 82 | 0.400 | −8.58896760 |
| Microprice weight 0 | 86 | 0.400 | −9.06269380 |
| Inventory aversion γ = 0 | 66 | 0.600 | −5.23074880 |
| Hard limit 0.200 ETH | 76 | 0.200 | −9.31761360 |
| Drawdown trigger 2 USDT | 16 | 0.400 | −2.26387460 |
| Seed 1032026 | 158 | 0.600 | −19.48225520 |
| Seed 1032027 | 114 | 0.400 | −15.54474520 |
| Seed 1032028 | 152 | 0.600 | −21.64484880 |
| Seed 1032029 | 172 | 0.400 | −17.88299280 |

The inventory skew reduced peak exposure on the main path at the cost of a larger loss. With the tighter stop the final market order filled at 00:11:54 UTC. No later orders were submitted. The 2 USDT threshold is a trading decision, and the additional loss includes crossing costs.

## Generated input and limitations

[generate.py](generate.py) writes synthetic quotes dated 1 January 2025 from 00:00:00 to 00:59:59 UTC. The date sets the clock. No historical ETH quotes are claimed. A local seeded Python random stream drives integer ticks and milli-ETH. A two-state Markov process switches from calm to fast with probability 1/200 per step and back with probability 1/40. Noise scales are 10 and 42 ticks, with occasional jumps. A persistent imbalance influences the following move, while current size, spread and depth change with the regime. Each side has at least 0.750 ETH available. Observed spreads range from 2 to 46 ticks with a 6-tick median.

The pinned `quotes.csv` uses ASCII, LF, a header and Unix milliseconds. SHA-256 is `ada53c9c44494d8c7af9d617bb2dbec0c7b3c23beee5d542b828f52484ca7ce1`. [import_quotes.py](import_quotes.py) rejects a mismatch. [verify.py](verify.py) reconstructs the active quotes, risk pauses, every new limit price, per-fill commissions, inventory and all 3,600 liquidation-side equity marks. A half-hour cutoff at `1735691399000000000` reproduced the first 41 fills and 1,800 marks exactly.

### What can go wrong

L1 snapshots lack trade prints, queue priority, hidden liquidity and network delays. The book cannot react to our orders. The law of price moves, the depth floor and the fill rule all affect how often a maker is picked off. Zero-latency cancellation in this simulator is optimistic. A live outage could prevent cancellation entirely. One simulated hour cannot support annual performance extrapolation. The plugin explicitly requires a backtest.

## Reproduce from the repository root

Use BYTEX Engine **1.0.3** at [`3019939dab7045b6fc9102ba1a93f1e6407f760e`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) with this directory present, .NET 10 (tested with SDK 10.0.405), Python 3.11+ (standard library, assertions enabled) and Bash. Start without a local `catalog` or `reports`. The commands leave the generated inputs and first replay in a temporary directory.

```bash
set -euo pipefail
test ! -e ./catalog && test ! -e ./reports || { echo "Use a clean checkout"; exit 1; }
ex=examples/community/slx202-quote-microprice-inventory-mm
tmp=$(mktemp -d)
run=quote-microprice-inventory-mm
dotnet restore tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj
dotnet build src/Bytex.Cli --no-restore
dotnet build "$ex/Slx202QuoteMicropriceMm.csproj" -o "$tmp/plugin"
python "$ex/generate.py" "$tmp/inputs" --seed 1032025 --count 3600
python "$ex/import_quotes.py" "$tmp/inputs"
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

[verify.py](verify.py) checks the saved report and compares every replay byte after excluding only the three wall-clock lines `runStarted`, `runFinished` and `elapsedSeconds`. [Engine timing](../../../src/Bytex.Backtest/BacktestEngine.cs) changes those values on every run. The two raw JSON files therefore differ. [result.json](result.json) is the untouched first report. All emitted CSV tables matched byte for byte. A reviewer on a different OS may see LF in place of Windows CRLF. The verifier reports this separately and still requires identical local replay bytes. The replay SHA-256 was `1c1a0040ae27f8ded8700e287761aa54197b9eac449a59547be0d4eaa5a36500`.

To run every additional test in the table, use `python "$ex/controls.py" "$tmp/plugin" "$tmp/controls"` in the same shell. It prints the extra input hashes and saves each config, log and report outside the submission. Use a new controls directory for a repeat.
