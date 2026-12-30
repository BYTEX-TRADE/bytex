#!/bin/sh
set -eu
ex=examples/community/astrorehan-weighted-repricing
dotnet build src/Bytex.Cli -c Release -m:1 -warnaserror
dotnet build "$ex/WeightedRepricing.csproj" -c Release -m:1 -warnaserror
dotnet run --file "$ex/Checks.cs" -c Release
python3 -B "$ex/fetch.py"
if [ ! -d "$ex/obj/cat10" ] || [ ! -d "$ex/obj/cat30" ]; then
    dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex"
fi
python3 -B "$ex/replay.py" "$@"
