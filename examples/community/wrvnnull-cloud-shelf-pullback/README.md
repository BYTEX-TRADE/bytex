# Cloud Shelf Pullback

Original community strategy by wrvnnull for the Bytex hackathon (Community Strategy track).

## Idea
Most trend entries either chase strength late or buy every dip inside a downtrend. This strategy only buys a pullback that is already recovering above a long-term trend shelf:

- Price above the Ichimoku cloud top (9/26/52) and conversion line above base line: the trend shelf is intact.
- Aroon Up (25) above 80: the uptrend is mature, not a one-bar spike.
- RSI (14) between 50 and 60: momentum has reclaimed the mid-zone after a pullback, but is not yet stretched enough to be chasing.
- ADX (14) above 25: the market is trending rather than ranging.

All conditions must hold together (nested cond.all). Entry is market, long-only, 50% of balance, only when flat.

## Market and timeframe
BTCUSDT spot, 4-hour bars.

## Exit and risk
Exit (act.close) when the conversion line crosses below the base line AND price closes back below the cloud top. Risk is controlled by 50% sizing, long-only spot exposure, only-when-flat entries, and the cloud-shelf invalidation exit. No leverage, no shorting, no averaging down.

## Files
- strategy.json - Engine v2 strategy document (schemaVersion 2.0)
- backtest.json - reproducible backtest config (SIM venue, 10000 USDT start)
- instrument.json - SIM BTCUSDT instrument used for the catalog
- result.json - validate and backtest output from the run below

## Reproduce
Data: Binance public 4h BTCUSDT klines, 2023-01-01 to 2026-12-20 (8695 bars), from https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=4h saved as btc.csv with header timestamp,open,high,low,close,volume (ISO-8601 UTC timestamps).

    dotnet build src/Bytex.Cli -c Release
    DLL=src/Bytex.Cli/bin/Release/net10.0/bytex.dll
    dotnet $DLL documents validate -d examples/community/wrvnnull-cloud-shelf-pullback/strategy.json
    cd examples/community/wrvnnull-cloud-shelf-pullback
    dotnet ../../../../$DLL catalog add-instrument -p ./catalog -f instrument.json
    dotnet ../../../../$DLL catalog import-csv -p ./catalog -f btc.csv -k bars -i bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider
    dotnet ../../../../$DLL backtest -c ./backtest.json

The catalog and reports directories are generated locally and are not committed.
