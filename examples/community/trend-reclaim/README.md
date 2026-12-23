# Trend Reclaim

This Bytex document demonstrates a long-only reclaim of EMA 26 on simulated BTC/USDT one-minute bars. EMA 26 must also remain above EMA 72 for 18 bars. Fixed size is 0.05 BTC, with an entry-anchored 2 ATR stop, a 1.5R target, and a 24-bar time stop. The strategy submits an entry only while flat.

## Reproduce

From the repository root with .NET 10, using PowerShell:

```powershell
$root = (Get-Location).Path
Set-Location examples/community/trend-reclaim
dotnet run --project "$root/examples/Bytex.Examples" -- write-sample-catalog ./catalog 5000
dotnet run --project "$root/src/Bytex.Cli" -- documents validate --document ./trend-reclaim.json --catalog ./catalog
dotnet run --project "$root/src/Bytex.Cli" -- backtest --config ./backtest.json
```

For an additional seed, from the same location use an empty catalog directory:

```powershell
dotnet run --project ./validation/SyntheticCatalog.csproj -p:BytexRoot="$root" -- ./catalog-47 47
```

Copy backtest.json and point data[0].catalogPath at the corresponding catalog and strategies[0].payload.documentPath at either trend-reclaim.json or validation/baseline.json. Use a fresh output directory per run.

## Results

The supplied CSV records 5,000 synthetic bars per seed, including every run. Seeds 7, 19 and 31 are the development set and 47, 83 and 107 are the reserved comparison set. The baseline uses EMA 18 and does not require persistent trend confirmation. Both use the same exit configuration and the instrument's built-in 0.1% maker/taker fee.

Across the three reserved seeds, trade commissions fell from 1,650.87 to 1,212.95 simulated USDT and net P&L improved from -1,221.88 to -933.75 simulated USDT. All six candidate runs still lost money after fees. Some runs had an open position at the end; see the open column. These are synthetic-engine checks without live capital or a claim of market profitability.

## Replay the published matrix

From the repository root with .NET 10 and PowerShell 7.2 or later:

~~~powershell
./examples/community/trend-reclaim/validation/replay.ps1
~~~

The script creates fresh catalogs and runs the baseline and candidate against the same 5,000 bars for each recorded seed. It validates both documents, checks closed and open counts exactly, and compares net P&L and fees to the cent against the checked-in results. Pass a new directory with `-OutputDirectory` to keep the logs, raw engine reports and `replayed-results.csv` together. Any mismatch exits with an error and points to the affected report. Replaying the selected seeds checks reproducibility of this synthetic example and does not measure performance on historical or live markets.
