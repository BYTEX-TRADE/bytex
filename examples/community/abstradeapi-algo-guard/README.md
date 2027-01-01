# AlgoGuard — paced breakout entry with a slippage circuit breaker

A Donchian breakout that does not buy the whole position in one market order. The entry is sent as a single
instruction and worked in equal slices over a few hours by a custom `OrderSchedule`; a circuit breaker measures every
slice fill against the price the instruction arrived at and cancels the rest when the filled average has drifted too
far. A breakout therefore either fills without the market running away, or stops early at the cost of the slices
already gone.

## The trading idea

The signal is a plain 40-bar Donchian breakout on hourly BTCUSDT spot candles: enter long when an hourly close is
above the highest high of the previous 40 bars. What is new is how the entry is executed.

- **The entry is an instruction, not an order.** The strategy submits one market order to the `PACED` execution
  algorithm with its own horizon, interval and tolerance. `PacedExecutionSchedule` receives it, divides the size into
  slices at the instrument's size increment, and sends the first slice immediately.
- **The pace comes from the engine's timer.** A timer fires once per interval and sends the next slice, so the entry
  is filled over hours instead of in the minute the signal appeared. The last slice absorbs the rounding remainder so
  the slices sum to the instruction exactly.
- **The breaker is the risk rule.** For every fill the schedule keeps the filled quantity and notional. The filled
  average is compared with the arrival price (mid, falling back to last, bid, ask). If the adverse move exceeds
  `max_slippage_bps`, the schedule cancels the parent order, which pulls the remaining slices, and publishes
  `algo-guard.halted` with the slippage in basis points. A runaway breakout costs the slices already filled rather
  than the full size at the runaway price.

Exits are not part of the instruction. Once an entry slice fills, the strategy protects the open position with a
reduce-only stop-market `stopAtrs` ATR below the filled average and a reduce-only limit target `targetAtrs` ATR above
it. When either fills, the order is fully closed and the sibling is cancelled. The position is closed at the end of
the run by the engine.

## Market, input and parameters

| Parameter | Value | Meaning |
| --- | --- | --- |
| Market | `bx-market:v2/BINANCE/BTCUSDT` | BTCUSDT spot, BINANCE |
| Input | `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` | 1-hour bars |
| `channelBars` | 40 | Donchian lookback (prior bars only) |
| `atrBars` | 20 | ATR period for the exit distances |
| `stopAtrs` / `targetAtrs` | 1.5 / 3 | stop and target distance in ATRs (2:1) |
| `riskPercent` | 1 | percent of free USDT risked to the stop |
| `maxBalancePercent` | 25 | cap on the quote balance one position may use |
| `entryHorizon` | 6 hours | how long the entry is worked |
| `entryInterval` | 1 hour | time between slices (6 slices) |
| `maxSlippageBps` | 25 | breaker tolerance; 0 disables it |

Sizing is the smaller of the risk budget (`free USDT * riskPercent / stopDistance`) and the balance cap, floored to
the instrument's size increment.

## Reproduce the run

Engine commit `0cc833d` (the commit this directory was submitted against). Data is Binance's public hourly kline
archive, January 2024 to December 2025, checksum-verified against the `.CHECKSUM` file published beside each monthly
zip. Nothing proprietary is needed.

From the repository root:

```sh
# 1. Fetch and verify the data, write a local catalog of 17,544 hourly bars.
python3 examples/community/abstradeapi-algo-guard/prepare_data.py examples/community/abstradeapi-algo-guard/algo-guard-data
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path examples/community/abstradeapi-algo-guard/algo-guard-data/catalog --file examples/community/abstradeapi-algo-guard/algo-guard-data/BTCUSDT.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path examples/community/abstradeapi-algo-guard/algo-guard-data/catalog --file examples/community/abstradeapi-algo-guard/algo-guard-data/BTCUSDT.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms

# 2. Build the strategy and load it as a plugin.
dotnet build examples/community/abstradeapi-algo-guard/AlgoGuardBreakout.csproj -c Release
mkdir -p examples/community/abstradeapi-algo-guard/bin/plugins
cp examples/community/abstradeapi-algo-guard/bin/Release/net10.0/AlgoGuardBreakout.dll examples/community/abstradeapi-algo-guard/bin/plugins/

# 3. Run the configuration. The working directory is the repository root.
dotnet run --project src/Bytex.Cli -- --plugins examples/community/abstradeapi-algo-guard/bin/plugins backtest --config examples/community/abstradeapi-algo-guard/backtest.json --output ./reports
```

The checksum of the downloaded CSV is printed by the script:
`d60f3df10ef118e1044aab1d4928e099cf4c02853e617b4bb342ea2148a1e46c`.

The configuration has `fillModelSeed: 7`. The strategy and the schedule use no random numbers, so the run is
deterministic and rerunning produces the same fills.

## Results

`result.json` is the engine output from that configuration. USDT, starting balance 100,000, fees 0.1%:

| | Breaker on (25 bps) | Breaker off |
| --- | --- | --- |
| Orders | 487 | 1,153 |
| Positions | 56 | 128 |
| Win rate | 44.6 % | 41.4 % |
| Ending balance | 103,779.13 USDT | 94,070.79 USDT |
| Net PnL | +3,779.13 (+3.78 %) | -5,929.21 (-5.93 %) |
| Max drawdown | 11.89 % | 14.72 % |
| Profit factor | 1.38 | 0.80 |
| Expectancy | +67.48 USDT | -46.32 USDT |
| Commissions | 2,622.57 USDT | 6,488.02 USDT |

The breaker tripped 16 times. Disabling it (`maxSlippageBps: 0`) is the comparison row; it is the same strategy with
one parameter changed.

This is a two-year spot run with taker fees on every entry slice, so the point is the risk rule rather than the
return: with the breaker the same signal loses 5.93 %, and the breaker turns it into +3.78 % with fewer, longer trades
and a smaller drawdown. It is not a claim of profitability.

## Tests

```sh
dotnet test examples/community/abstradeapi-algo-guard/Tests/AlgoGuardBreakout.Tests.csproj
```

Four tests inside `BacktestEngine`:

- `A_breakout_enters_in_slices_and_attaches_reduce_only_exits` — a breakout produces slices that sum to the parent
  size, each bound to the parent by `ExecSpawnId`, and the position gets a reduce-only stop and target.
- `The_breaker_pulls_the_rest_of_the_entry_when_the_price_runs_away` — a 3 % per bar run-up trips the breaker, every
  parent order ends cancelled, and exits are attached to what did fill.
- `A_quiet_market_with_no_breakout_is_not_traded` — no close above the channel, no trades.
- `The_same_run_twice_gives_the_same_fills` — two runs of the same input give identical fills.

## Files

| File | Role |
| --- | --- |
| `AlgoGuardBreakout.cs` | Strategy: signal, sizing, entry instruction, exit protection. |
| `PacedExecutionSchedule.cs` | `PACED` execution algorithm: slices, timer, slippage breaker. |
| `AlgoGuardPlugin.cs` | Makes the assembly loadable with `--plugins`. |
| `AlgoGuardBreakout.csproj` | Builds the strategy against the engine. |
| `Tests/` | xUnit tests. |
| `prepare_data.py` | Downloads and checksum-verifies the input data. |
| `backtest.json` | Engine configuration used for `result.json`. |
| `result.json` | Engine result for that configuration. |
