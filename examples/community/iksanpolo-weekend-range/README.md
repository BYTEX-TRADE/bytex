# BTC/USDT weekend range breakout

A long-only C# example for the ByteX simulator. It builds a range from all 48 hourly candles that open on Saturday or Sunday UTC. A missing candle invalidates that weekend. On Monday, it buys 0.01 BTC once when an hourly candle closes strictly above the range high. The final Monday candle cannot trigger a new position. An open position closes when an hourly close reaches or falls below the range midpoint, or at Tuesday 00:00 UTC. The midpoint rule is evaluated on candle closes.

The range is locked to the completed UTC weekend. It stays fixed throughout Monday and expires when Monday ends. The entry limit remains in effect after an exit, so another Monday breakout cannot reopen the position.

## Data and assumptions

- ByteX Engine 1.0.1 commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Build verified locally using .NET SDK 10.0.405.
- [Binance public spot BTCUSDT archive](https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2026-08.zip), one-hour candles with opens from 1 August 00:00 through 31 August 23:00 UTC, 2026. The preparation script checks the archive SHA-256 and only publishes each bar to the engine at the next hour, when its OHLC values are available.
- The simulated cash account starts with 10,000 USDT and 0 BTC. Market orders use the simulator's closing price, with 0.10% fees per fill, zero configured latency, and the engine's default fill seed and size rules. No slippage is configured. The result covers one month.

## Reproduce

Copy this directory to `examples/community/iksanpolo-weekend-range/` in a checkout at the commit above. From the checkout root, use Bash with .NET 10, Python 3, and curl.

```bash
entry="examples/community/iksanpolo-weekend-range"
dotnet build src/Bytex.Cli
dotnet build "$entry/WeekendRange.csproj"
mkdir -p weekend-range-input
curl -fSL -o weekend-range-input/BTCUSDT-1h-2026-08.zip \
  https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2026-08.zip
python3 "$entry/prepare-bars.py" weekend-range-input/BTCUSDT-1h-2026-08.zip weekend-range-input/bars.csv

bytex() { dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll "$@"; }
bytex catalog add-instrument --path weekend-range-catalog --file "$entry/instrument.definition"
bytex catalog import-csv --path weekend-range-catalog --file weekend-range-input/bars.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
bytex catalog check --path weekend-range-catalog
bytex --plugins "$entry/bin/Debug/net10.0" backtest --config "$entry/backtest.json" --output weekend-range-reports/run-1
bytex --plugins "$entry/bin/Debug/net10.0" backtest --config "$entry/backtest.json" --output weekend-range-reports/run-2
```

Start with a fresh catalog so the input is imported once. Both runs should report 744 bars, six fills, three closed positions and zero open positions. On Engine 1.0.1, the ending balance was 9,996.2208481 USDT (PnL -3.7791519 USDT, fees 4.1338519 USDT), and the maximum drawdown was 8.0760341 USDT (0.08%). Wall-clock timestamps and elapsed times vary across runs.
