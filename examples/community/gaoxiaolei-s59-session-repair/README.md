# Session repair

Can the first recovery of a session's opening price be isolated without repeatedly trading noisy recrosses? The running low remembers the downside excursion. A short confirmation window filters single-bar rebounds. The one-shot gate limits turnover even when a stop is hit early.

## Rules

- Evaluate each completed SIM BTCUSDT spot one-minute bar. The engine starts a session at the first bar stamped on each UTC date and stores that bar's open.
- Require the running low to be at least 0.30% below that open. Compute the signed gap as 100 × (low − open) / open. The low is the minimum observed so far. No final daily low enters the decision.
- Require three consecutive closes strictly above the open with the excursion already satisfied on each bar. A close at or below the open resets the count. The third qualifying close must occur by session bar 960 inclusive. The session-start pulse resets the one-shot gate, so a second recovery cannot trigger a second entry that day.
- When flat, buy 0.05 BTC at market. Place a stop 0.6% below the fill and a target 1.2% above it. Close after 360 bars if still open. No trailing stop, shorting, leverage or scaling in. Only the BTC quantity is fixed. The USDT at risk varies with price and execution.

## Reproduction

Tested with Bytex 0.11.0 at `a0e400c3438e29dd0839bca6b081491c097606b2`, macOS 26.2 arm64, .NET SDK 10.0.405. Use the repository root and a fresh `session-catalog`. The configuration resolves paths from the current directory.

```sh
entry=examples/community/gaoxiaolei-s59-session-repair
dotnet build -c Release
dotnet run -c Release --no-build --project examples/Bytex.Examples -- write-sample-catalog ./session-catalog 43200
dotnet run -c Release --no-build --project src/Bytex.Cli -- documents validate --document "$entry/strategy.json" --catalog ./session-catalog
dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$entry/backtest.json" --output ./session-reports
dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$entry/backtest.json" --output ./second
```

The sample generator uses `TestData.RandomWalkBars` with seed 7, starting price 50,000 USDT and 43,200 minute bars, stamped 2025-01-01 00:01 through 2025-01-31 00:00 UTC. Cash starts at 100,000 USDT and zero BTC. Both maker and taker rates are 0.1% of notional per fill. The run uses the SIM venue's default bar matching, including the default 10% volume participation limit. No fills hit the cap. No custom slippage, latency model or parameter overrides.

## Checks

| Metric | Observed |
| --- | ---: |
| Orders / fills | 51 / 32 |
| Closed / open positions | 16 / 0 |
| Winners / losers | 12 / 4 |
| Fees | 185.26760750 USDT |
| Net P&L | +355.96189250 USDT |
| Ending balance | 100,355.96189250 USDT |
| Maximum drawdown | 223.11252550 USDT (0.22199%) |

Compare both generated `session-repair/result.json` files with the one here, excluding only `runStarted`, `runFinished` and `elapsedSeconds`. All other fields matched locally, including every equity point and fill. The first position on Jan 1 stopped out after 34 minutes. The Jan 4 position lasted exactly 360 minutes. There were 16 distinct entry dates and three six-hour holds.

The data generator has positive drift and this is one short path. The result checks execution and reproducibility. It cannot establish a trading edge. Fees, gaps and fill timing can change the outcome on real data.

AI assistance was used to design and run the document and prepare the evidence.

## Intrabar sensitivity

The default OHLC path visits the extreme nearer the open first. On this dataset, forcing each possible order of the extremes yielded byte-identical fill CSVs. Run this after the commands above to check how much the result depends on that assumption.

```sh
for mode in highFirst lowFirst; do
  sed "s/\"accountType\": \"cash\"/\"accountType\": \"cash\", \"barExecution\": \"$mode\"/" "$entry/backtest.json" > "$mode.json"
  dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$mode.json" --output "./$mode"
  cmp session-reports/session-repair/fills.csv "$mode/session-repair/fills.csv" || exit 1
done
```
