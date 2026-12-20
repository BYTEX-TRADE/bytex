# Data requirements

- Instrument: `BTCUSDT` via market key `bx-market:v2/SIM/BTCUSDT`
- Candles: 15-minute, `last` price, provider source, as declared in
  `strategy.json` (`candleSeriesDefinitions`).
- Warmup: 288 bars before any signal is acted on.
- Required fields per candle: open time, open, high, low, close, volume.
- Gaps or duplicate timestamps must fail validation rather than being
  silently forward-filled.
- The executed range, source snapshot and bar count belong in
  `result.json`; this packet ships no market data files.
