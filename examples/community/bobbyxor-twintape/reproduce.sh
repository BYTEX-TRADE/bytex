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
    gzip -dc "$root/runs.json.gz" | cmp runs.json -
    sha256sum -c "$root/SHA256SUMS"
    python3 "$root/verify.py" "$root/result.json"
fi
if [[ ${1:-} == --history || ${1:-} == --all ]]; then
    cache=${TT_HISTORY_DIR:-"$work/history"}
    python3 "$root/history.py" "$cache"
    dotnet "$root/Lab/bin/Release/net10.0/Lab.dll" --study "$cache" > study.json
    python3 "$root/check_study.py" "$cache"
    gzip -dc "$root/study.json.gz" | cmp study.json -
    sha256sum -c "$root/STUDY.sha256"
fi
if [[ ${1:-} == --spot || ${1:-} == --all ]]; then
    spot_cache=${TT_SPOT_DIR:-"$work/spot"}
    python3 "$root/spot.py" "$spot_cache"
    dotnet "$root/Lab/bin/Release/net10.0/Lab.dll" --spot "$spot_cache" > spot.json
    python3 "$root/check_study.py" "$spot_cache" --spot
    gzip -dc "$root/spot.json.gz" | cmp spot.json -
    sha256sum -c "$root/SPOT.sha256"
fi
