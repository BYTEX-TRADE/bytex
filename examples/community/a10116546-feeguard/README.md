# FeeGuard | BTC spot rebalancing under a monthly fee budget

How much allocation drift will a portfolio accept to save fees? On the 2025 BTC/USDT path, the fixed ±3 percentage point band finished ahead at all three fee rates. FeeGuard paid less to rebalance and had lower measured drawdown at high fees, but tracked its target less closely in the 50 bps test. All four strategies lost money over the year.

## Reproduce the experiment

Use BYTEX [v1.0.3](https://github.com/BYTEX-TRADE/bytex/releases/tag/v1.0.3), commit `861579d4de8e525087ecb58f7569b8584a2b1ac3`, .NET 10 SDK and PowerShell 7.2+. Put this directory directly under `examples/community/`. From inside the directory, run

```powershell
pwsh -NoProfile -File ./reproduce.ps1
```

The script builds the CLI and the local C# plugin, fetches the monthly archives, validates the data, imports a new catalog, then runs four modes × three fee schedules, two component checks and a second baseline FeeGuard run. It leaves the checked-in reference intact. Each execution creates a fresh subdirectory under `reports/`. Look for `PASS` and the generated `comparison.csv`. The first run requires NuGet access or cached packages.

To reuse local market data, place the 12 monthly ZIPs in `data/` and add `-Offline` to the command. This flag only affects market data. Alternatively supply `-CsvPath` with an absolute path to the exact merged CSV. These runs were checked on Windows 11 with SDK 10.0.403 using cached monthly archives.

The script builds `src/Bytex.Cli/Bytex.Cli.csproj` from the engine root and `src/FeeGuard/FeeGuard.csproj` from here in Release. It copies the plugin build output to `plugins/feeguard/` inside the generated run directory. To run the baseline again manually, set `$strategy` to this directory's absolute path, switch to that generated directory containing `catalog/` and `plugins/`, then run

```powershell
$cli = "$strategy/../../../src/Bytex.Cli/bin/Release/net10.0/bytex.dll"
dotnet $cli --plugins ./plugins backtest --config "$strategy/backtest.json" --output ./manual
```

## Data and execution

- Binance spot BTCUSDT 1h [monthly archive](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/1h/), files `BTCUSDT-1h-2025-01.zip` through `BTCUSDT-1h-2025-12.zip`. The script reads the first six fields, converts microsecond open timestamps to milliseconds, and checks 8,760 consecutive hours from Jan 1 00:00 through Dec 31 23:00 UTC.
- The merged CSV uses UTF-8 with BOM and CRLF. SHA-256 is `642CDDE8A369E6AD90F2DCF6AA1936C1D4E9DE5F14BA63E964736A2C05B9A2A9`. A mismatch aborts the run.
- The SIM venue models an unleveraged cash account with netting and OHLC path execution. Signals use bar closes. Timestamps label the opening hour. Fills are simulated and cannot establish live tradability. The initial 100,000 USDT funds a market order targeting 50% BTC on the first bar. Order sizing rounds down to 0.000001 BTC with a 250 USDT minimum intended notional. The final BTC balance is marked to the last close, without a liquidation trade.
- The 10 bps run uses the instrument's 0.001 maker/taker fees. The other runs set the venue's percent fee model to 0.002 or 0.005 per fill. Only the fee schedule and run label change between tiers. No random sampling or parameter optimization occurs in the runner.

## Rules

A holds after the initial purchase. B checks once at the first bar of each new UTC day. C trades back to 50% when the absolute deviation exceeds three percentage points. B and C respect the same minimum order threshold. All modes await outstanding orders.

D estimates the quote-currency fee rate from the latest positive commission divided by the fill notional, using the instrument taker rate before the first fill. At each eligible bar it computes

```text
band = clamp(0.010 + 10 × fee_rate + ATR(24) / close, 0.015, 0.080)
```

Before ATR warms up its contribution is zero. Beyond the band, D targets 50% plus or minus a quarter of the band on the current side. A routine order is skipped if its estimated fee plus rebalancing fees paid this month exceeds 0.02% of equity at the first bar of the UTC month. Initial purchase fees are excluded. Above 56% BTC, a priority sell targets 50% regardless of budget. Its fees still count. This is a trigger evaluated on bars, not a guaranteed intrabar cap. The calibration assumes commissions in USDT.

## Results

Equity and rebalancing fees are in USDT. Rebalancing order counts and fees exclude the initial purchase. Returns include all fees. Drawdown and mean absolute weight drift come from the strategy's eligible bar observations before rebalancing. Drift is in percentage points from 50%. [Full metrics](comparison.csv) include total fees and final balances.

| Fee (bps) | Mode | Final equity | Return | Max drawdown | Orders | Rebalance fees | Mean drift |
|---:|---|---:|---:|---:|---:|---:|---:|
|10|A Hold|96,344.58|−3.66%|19.89%|0|0.00|2.92|
|10|B Daily|97,896.29|−2.10%|18.96%|197|127.36|0.27|
|10|C Fixed|98,084.66|−1.92%|18.86%|11|35.87|1.00|
|10|D FeeGuard|97,676.47|−2.32%|18.86%|10|22.64|0.81|
|20|A Hold|96,294.56|−3.71%|19.90%|0|0.00|2.93|
|20|B Daily|97,721.80|−2.28%|18.97%|198|254.46|0.27|
|20|C Fixed|98,214.64|−1.79%|18.80%|12|77.60|0.96|
|20|D FeeGuard|97,899.63|−2.10%|18.74%|6|36.67|1.15|
|50|A Hold|96,144.47|−3.86%|19.92%|0|0.00|2.96|
|50|B Daily|97,214.17|−2.79%|19.02%|198|634.39|0.27|
|50|C Fixed|97,962.00|−2.04%|18.82%|12|193.99|0.96|
|50|D FeeGuard|97,916.51|−2.08%|17.84%|1|34.03|2.61|

### What did the budget actually prevent?

At 50 bps, D spent 94.6% less on rebalancing than B. Including the initial purchase, total fees fell from 884.53 to 284.17 USDT, a 67.9% reduction. The 854 budget blocks count hourly evaluations. The same unresolved deviation may recur for many bars. The following controlled reruns change one setting at a time.

| 50 bps case | Budget blocks | Overrides | Rebalance orders | Rebalance fees | Equity | Max drawdown |
|---|---:|---:|---:|---:|---:|---:|
|D as submitted|854|1|1|34.03|97,916.51|17.84%|
|Nonbinding budget, 10,000 bps per month|0|1|2|60.74|97,753.58|18.26%|
|Override threshold raised to 100% BTC|134|0|0|0.00|96,144.47|19.92%|

Relaxing the budget adds just one rebalance on this path. Disabling the override reproduces A's final equity. D's maximum absolute drift reached 9.25 percentage points at 50 bps. These observations cover one market and one year. A different price path could reverse the ranking.

### Regression checks

The runner checks all 14 summary rows against [comparison.csv](comparison.csv), reconciles final equity, total fees and order counts against engine results, and rejects faults or incomplete input. It compares two D runs at 10 bps against [result.json](result.json), excluding only run start time, finish time and elapsed seconds. Expect 8,760 iterations, 11 total orders, 49,260.99979079 USDT and 0.552384 BTC ending balances, −2,323.52585273 USDT P&L and 72.67048950 USDT total commissions.

AI assistance was used in implementation, testing and documentation.
