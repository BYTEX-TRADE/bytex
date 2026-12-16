# One source per computed time bar

Ticks and provider bars can describe the same trades. Adding their volumes
counts the trades twice. The service uses the first eligible input in each
window to select raw ticks or one provider series. Closing or dropping the
window releases that choice. This assumes a complete feed for the window.
A partial feed cannot be reconciled with another feed from OHLCV alone.

A provider interval must divide the target interval evenly. For example, a
two-minute candle can cross a five-minute boundary. There is no way to split
its high, low and volume between the two windows from the candle alone.
