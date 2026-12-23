
#requires -Version 7.2
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path ([IO.Path]::GetTempPath()) ("trend-reclaim-" + [guid]::NewGuid().ToString("N"))),
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../../..')).Path
$cli = Join-Path $root 'src/Bytex.Cli/Bytex.Cli.csproj'
$catalogProject = Join-Path $PSScriptRoot 'SyntheticCatalog.csproj'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }
New-Item -ItemType Directory -Path $output | Out-Null

function Invoke-Dotnet {
    param([string[]]$Arguments, [string]$Log)
    & $Dotnet @Arguments *> $Log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $Log -Tail 12 | Write-Host
        throw "dotnet exited $LASTEXITCODE. See $Log"
    }
}

function Round-Money($Amount) {
    [math]::Round([decimal]$Amount, 2)
}

Invoke-Dotnet @('build', $cli) (Join-Path $output 'build-cli.log')
Invoke-Dotnet @('build', $catalogProject, "-p:BytexRoot=$root") (Join-Path $output 'build-catalog.log')

$matrix = Import-Csv (Join-Path $PSScriptRoot 'results.csv')
$template = Get-Content -LiteralPath (Join-Path $source 'backtest.json') -Raw
$results = foreach ($group in ($matrix | Group-Object seed)) {
    $seed = $group.Name
    $seedDir = Join-Path $output "seed-$seed"
    New-Item -ItemType Directory -Path $seedDir | Out-Null
    $catalog = Join-Path $seedDir 'catalog'
    Invoke-Dotnet @('run', '--no-build', '--project', $catalogProject, '--', $catalog, $seed) (Join-Path $seedDir 'catalog.log')

    foreach ($expected in $group.Group) {
        $variant = $expected.variant
        $document = switch ($variant) {
            'baseline'  { Join-Path $PSScriptRoot 'baseline.json' }
            'candidate' { Join-Path $source 'trend-reclaim.json' }
            default { throw "Unexpected variant '$variant' for seed $seed." }
        }
        $configPath = Join-Path $seedDir "$variant.json"
        $reports = Join-Path $seedDir $variant
        $config = $template | ConvertFrom-Json -Depth 32
        $config.data[0].catalogPath = $catalog
        $config.strategies[0].payload.documentPath = $document
        $config.outputDirectory = $reports
        $config | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath $configPath -Encoding utf8

        Invoke-Dotnet @('run', '--no-build', '--project', $cli, '--', 'documents', 'validate', '--document', $document, '--catalog', $catalog) (Join-Path $seedDir "$variant-validation.log")
        Invoke-Dotnet @('run', '--no-build', '--project', $cli, '--', 'backtest', '--config', $configPath) (Join-Path $seedDir "$variant-backtest.log")

        $resultPath = Join-Path (Join-Path $reports $config.engine.runId) 'result.json'
        $run = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json -Depth 64
        $currency = $run.currencies | Where-Object currency -EQ 'USDT'
        if ($run.iterations -ne 5000 -or @($run.faultedStrategies).Count -ne 0 -or -not $currency) {
            throw "Incomplete or faulted run for seed $seed ($variant). See $resultPath"
        }

        $row = [pscustomobject]@{
            seed    = $seed
            split   = $expected.split
            variant = $variant
            closed  = $run.trades.closedPositions
            open    = $run.trades.openPositions
            pnl     = Round-Money $currency.totalPnl
            fees    = Round-Money $currency.totalCommissions
        }
        if ($row.closed -ne [int]$expected.closed -or $row.open -ne [int]$expected.open -or
            $row.pnl -ne (Round-Money $expected.pnl) -or $row.fees -ne (Round-Money $expected.fees)) {
            throw "Recorded counts or rounded USDT values did not match for seed $seed ($variant). See $resultPath"
        }
        $row
    }
}

$results | Export-Csv -LiteralPath (Join-Path $output 'replayed-results.csv') -Encoding utf8
Write-Host "Verified $(@($results).Count) synthetic runs against results.csv. Reports: $output"
