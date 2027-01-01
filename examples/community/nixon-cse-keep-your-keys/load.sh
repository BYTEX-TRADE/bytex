#!/bin/sh
# Load the prepared candles into a Bytex catalog, once per exchange. Usage: sh load.sh BTCUSDT ./data ./catalog
set -e
for x in EXCHANGE1 EXCHANGE2 EXCHANGE3; do
  dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument --path "$3" --file "$2/$x.json"
  dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv --path "$3" --file "$2/candles.csv" --kind bars \
    --instrument "bx-market:v2/$x/$1" --candle-series "bx-candle:v2/$x/$1/minute/5/last/provider" --timestamp-format unix_ms
done
