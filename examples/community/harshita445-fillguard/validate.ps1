param([string]$Dotnet = 'dotnet', [string]$Output = 'fillguard-validation', [switch]$Holdout)
$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 does not support ConvertFrom-Json -AsHashtable.
function ConvertTo-ConfigMap {
    param($Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [System.Management.Automation.PSCustomObject]) {
        $map = @{}
        foreach ($p in $Value.PSObject.Properties) {
            $map[$p.Name] = ConvertTo-ConfigMap $p.Value
        }
        return $map
    }
    if ($Value -is [System.Array]) {
        $items = @()
        foreach ($item in $Value) { $items += ,(ConvertTo-ConfigMap $item) }
        return ,$items
    }
    return $Value
}
function Read-Config {
    param([string]$Path)
    $parsed = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    return (ConvertTo-ConfigMap $parsed)
}
function Write-Config {
    param($Config, [string]$Path)
    [System.IO.File]::WriteAllText($Path, ($Config | ConvertTo-Json -Depth 20), (New-Object System.Text.UTF8Encoding($false)))
}
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
Push-Location $repo
try {
    $project = Join-Path $PSScriptRoot 'FillGuard.csproj'
    $out = New-Item -ItemType Directory -Force $Output
    $out = $out.FullName
    & $Dotnet build $project --nologo
    if ($LASTEXITCODE) { throw 'FillGuard build failed' }
    & $Dotnet build src/Bytex.Cli --nologo
    if ($LASTEXITCODE) { throw 'CLI build failed' }
    $binary = Join-Path $PSScriptRoot 'bin/Debug/net10.0/FillGuard.dll'
    & $Dotnet $binary self-test
    if ($LASTEXITCODE) { throw 'Self-tests failed' }
    $plugins = New-Item -ItemType Directory -Force (Join-Path $out 'plugins')
    Copy-Item $binary $plugins.FullName -Force
    $seeds = if ($Holdout) { @(101,211,307) } else { @(7,19,41) }
    $modes = if ($Holdout) { @('baseline','guard') } else { @('baseline','guard','periodic') }
    foreach ($seed in $seeds) {
        foreach ($scenario in 'normal','stress') {
            $catalog = Join-Path $out "catalog-$seed-$scenario"
            if (Test-Path $catalog) { throw "Use a fresh -Output directory; catalog already exists: $catalog" }
            & $Dotnet $binary catalog $catalog $seed $scenario
            if ($LASTEXITCODE) { throw 'Catalog generation failed' }
            foreach ($mode in $modes) {
                $id = "fg-$seed-$scenario-$mode"
                $cfg = Read-Config (Join-Path $PSScriptRoot 'backtest.json')
                $cfg.engine.runId = $id
                $cfg.data[0].catalogPath = $catalog
                $cfg.strategies[0].payload.mode = $mode
                $cfg.outputDirectory = Join-Path $out 'reports'
                $cfgPath = Join-Path $out "$id.json"
                Write-Config $cfg $cfgPath
                & $Dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll --plugins $plugins.FullName backtest --config $cfgPath --output $cfg.outputDirectory *> (Join-Path $out "$id.log")
                if ($LASTEXITCODE) { throw "Backtest failed: $id" }
                Write-Host "$id passed"
            }
        }
        if ($Holdout) {
            foreach ($scenario in 'lowliquidity','prob-one') {
                foreach ($mode in $modes) {
                    $id = "fg-$seed-$scenario-$mode"
                    $cfg = Read-Config "$out/fg-$seed-stress-$mode.json"
                    $cfg.engine.runId = $id
                    if ($scenario -eq 'lowliquidity') { $cfg.venues[0].barVolumeShare = 0.02 }
                    else { $cfg.venues[0].probSlippage = 1 }
                    $cfgPath = Join-Path $out "$id.json"
                    Write-Config $cfg $cfgPath
                    & $Dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll --plugins $plugins.FullName backtest --config $cfgPath --output $cfg.outputDirectory *> (Join-Path $out "$id.log")
                    if ($LASTEXITCODE) { throw "Backtest failed: $id" }
                    Write-Host "$id passed"
                }
            }
        }
    }
    # Match activity after measuring the guard; choose slots without looking at outcomes.
    foreach($seed in $seeds){
        $summary=(Get-Content "$out/fg-$seed-stress-guard.log" | Select-String 'FG_SUMMARY').Line
        $stats=@{}
        foreach($m in [regex]::Matches($summary,'(\w+)=(\d+)')){$stats[$m.Groups[1].Value]=[int]$m.Groups[2].Value}
        foreach($controlSeed in 101,202,303){
            $id="fg-$seed-stress-matched-$controlSeed"
            $cfg=Read-Config "$out/fg-$seed-stress-guard.json"
            $cfg.engine.runId=$id
            $cfg.strategies[0].payload.mode='matched'
            $cfg.strategies[0].payload.controlTotalOpportunities=$stats.opportunities
            $cfg.strategies[0].payload.controlEntries=$stats.entries
            $cfg.strategies[0].payload.controlProbes=$stats.probes
            $cfg.strategies[0].payload.controlSeed=$controlSeed
            $cfgPath=Join-Path $out "$id.json"
            Write-Config $cfg $cfgPath
            & $Dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll --plugins $plugins.FullName backtest --config $cfgPath --output $cfg.outputDirectory *> (Join-Path $out "$id.log")
            if($LASTEXITCODE){throw "Backtest failed: $id"}
            Write-Host "$id passed"
        }
    }
    & (Join-Path $PSScriptRoot 'summarize.ps1') -Output $out
} finally { Pop-Location }


