#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
export NUGET_HTTP_CACHE_PATH="${NUGET_HTTP_CACHE_PATH:-${TMPDIR:-/tmp}/tt-nuget}"
dotnet test Tests -c Release
dotnet build ../../../src/Bytex.Cli -c Release
work=$(mktemp -d)
root=$PWD
mkdir -p "$work/plugins/TwinTape"
cp Plugin/bin/Release/net10.0/TwinTape.dll "$work/plugins/TwinTape/"
cp backtest.json "$work/"
cd "$work"
dotnet "$root/Lab/bin/Release/net10.0/Lab.dll" --catalog >runs.json
dotnet "$root/Lab/bin/Release/net10.0/Lab.dll" >repeat.json
cmp runs.json repeat.json
dotnet "$root/../../../src/Bytex.Cli/bin/Release/net10.0/bytex.dll" --plugins plugins backtest --config backtest.json
cp reports/twintape-recovery/result.json .
python3 "$root/verify.py"
echo "Artifacts in $work"
if test -f "$root/SHA256SUMS"; then
    sha256sum -c "$root/SHA256SUMS"
    python3 "$root/verify.py" "$root/result.json"
fi
