# VWAP Reclaim + ADX (panjipn)

Community strategy by [@panjipn](https://github.com/panjipn) for the Bytex hackathon.

## Idea

Trade only when price reclaims the session VWAP in the direction of an established trend. ADX filters out range-bound sessions where VWAP reclaims are mostly noise.

## Rules

- Universe / timeframe: liquid crypto perpetuals (e.g. BTCUSDT), 15m bars.
- Trend filter: ADX(14) >= 20 and +DI > -DI for longs (mirror for shorts).
- Entry (long): previous close below session VWAP, current close crosses back above VWAP, and the reclaim bar closes in its upper half.
- Entry (short): mirror image around VWAP with -DI > +DI.
- Stop: 1.0 x ATR(14) beyond the reclaim bar extreme, or a close back through VWAP, whichever comes first.
- Target: 2R, with the stop moved to break-even at 1R.
- Risk: fixed fractional, 0.5% of equity per trade; one position per symbol.
- Session reset: VWAP anchors to the UTC day; no new entries in the last 30 minutes of the session.

## Files

- `strategy.json` - machine-readable parameters for the rules above.

## Notes

Paper/backtest only until validated on the user's own data. Educational example, not financial advice. No live-trading credentials or private data are included.
