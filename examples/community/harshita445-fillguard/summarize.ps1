param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$rows = foreach($f in Get-ChildItem $Output -Filter 'fg-*.log'){
    $values = foreach($line in Get-Content $f.FullName | Select-String 'FG_ORDER '){
        $d=@{}
        foreach($m in [regex]::Matches($line.Line,'(\w+)=([^ ]+)')){$d[$m.Groups[1].Value]=$m.Groups[2].Value}
        if([decimal]$d.qty -gt 0){$d}
    }
    $notional=0d;$cost=0d;$nativeQty=0d;$qty=0d;$nativeCost=0d;$nativeNot=0d;$partial=0;$bad=0
    foreach($v in $values){
        $qty+=[double]$v.qty;$cost+=[double]$v.cost;$notional+=[double]$v.qty*[double]$v.ref
        $nativeQty+=[double]$v.nativeQty;$nativeCost+=[double]$v.nativeCost;$nativeNot+=[double]$v.nativeNotional
        if([int]$v.fragments -gt 1){$partial++}
        if([double]$v.bps -gt 8){$bad++}
    }
    $stats=@{}
    foreach($m in [regex]::Matches((Get-Content $f.FullName | Select-String 'FG_SUMMARY').Line,'(\w+)=(\d+)')){$stats[$m.Groups[1].Value]=[int]$m.Groups[2].Value}
    $pnl=(Get-Content "$Output/reports/$($f.BaseName)/summary.txt" | Select-String '\[USDT\]').Line
    $draw=(Get-Content "$Output/reports/$($f.BaseName)/summary.txt" | Select-String 'max drawdown' | Select-Object -First 1).Line
    $positions=(Get-Content "$Output/reports/$($f.BaseName)/summary.txt" | Select-String 'Positions:').Line
    [pscustomobject]@{
        Run=$f.BaseName;Entries=$stats.entries;Blocked=$stats.blocked;Probes=$stats.probes;Exits=$stats.exits;Pending=$stats.pending
        OpenPositions=[int][regex]::Match($positions,'open (\d+)').Groups[1].Value
        EntryQty=[math]::Round($qty,4);CostUSDT=[math]::Round($cost,4)
        CostBps=$(if($notional){[math]::Round(10000*$cost/$notional,4)})
        NativeCoveragePct=$(if($qty){[math]::Round(100*$nativeQty/$qty,2)})
        NativeBps=$(if($nativeNot){[math]::Round(10000*$nativeCost/$nativeNot,4)})
        Partial=$partial;Bad=$bad
        PnL=[regex]::Match($pnl,'pnl ([\-\d,.]+)').Groups[1].Value
        Drawdown=[regex]::Match($draw,'max drawdown ([\d,.]+)').Groups[1].Value
    }
}
$rows | Export-Csv (Join-Path $Output 'metrics.csv') -NoTypeInformation
$rows | Format-Table Run,Entries,Blocked,Probes,CostBps,NativeCoveragePct,Partial,PnL,Drawdown

