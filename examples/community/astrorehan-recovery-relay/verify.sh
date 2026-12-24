#!/bin/sh
# Run from a fresh checkout on Linux with .NET 10 and Python 3.11 or newer.
set -eu
export PYTHONDONTWRITEBYTECODE=1
ex=examples/community/astrorehan-recovery-relay
(cd "$ex" && sha256sum -c FROZEN.sha256)
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/Relay.csproj" -c Release -m:1
dotnet run --file "$ex/Checks.cs" -c Release
python3 "$ex/fetch.py"
(cd "$ex/obj" && sha256sum -c ../hourly.sha256)
for fee in 10 30
do
    dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj" "$fee"
done
python3 "$ex/run.py"
python3 "$ex/audit.py"
python3 "$ex/rolling.py"
python3 "$ex/cap.py"
python3 "$ex/diagnostics.py"
python3 "$ex/trace.py"
python3 "$ex/score.py"
for file in "$ex"/evidence/*
do
    cmp "$file" "$ex/obj/$(basename "$file")"
done
echo 'All evidence reproduced.'
