# Capitulation range reclaim

DoraHacks **Community strategy** track entry. AI disclosure: AI tools drafted the strategy document and this README; the validation and backtest below were actually run on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64.

## Idea

Most dip-buying rules buy weakness while it is still falling, or wait for a trend filter to turn and pay up. This one buys a specific bar shape: a **downside climax that failed**. On a 4-hour bar, sellers stretched price far below its mean and expanded the bar's range, yet by the close buyers had reclaimed the upper part of that same bar. That combination — stretch + climax range + intrabar reclaim + washed-out momentum — is the entry; there is no separate confirmation bar and no trend filter, because the reclaim inside the climax bar is the signal.

- **Stretch:** close at least 3% below EMA(50) (`ind.distance`, percent).
- **Climax:** bar range (high − low) at least 2.0 × ATR(14).
- **Reclaim:** close location (close − low) / (high − low) at least 0.55.
- **Washout:** RSI(14) at or below 40.
- **Entry:** market buy at that bar's close, long only, one position at a time, 20% of balance.
- **Risk:** stop 1.0 ATR below entry, target 1.6R, breakeven trail after 1R, 30-bar (5-day) time stop, 12-bar cooldown after a losing close.
- **Market/timeframe:** OKX BTC-USDT spot, 4-hour bars. JSON strategy document only — no C#.

Parameters (`stretchPct`, `wideAtr`, `closeLoc`, `rsiCap`, `sizePct`) are document parameters and can be swept with `parameterOverrides`. This is deliberately different from expansion-bar momentum entries: it fades a stretched downside climax instead of following a wide bar in the trend direction, and it trades rarely (14 positions in ~3 years) rather than on every expansion.

## Data

Real public data, no credentials: OKX `GET /api/v5/market/history-candles?instId=BTC-USDT&bar=4H`, paginated with `after`, confirmed candles only (`confirm=1`), 2024-01-01T00:00Z → 2026-12-19T16:00Z, **6,503 bars**. `fetch-data.py` regenerates the CSV (`timestamp,open,high,low,close,volume`, unix_ms); the CSV itself is not redistributed and its SHA-256 is in `data-checksums.txt`. The window spans a full bull run and the 2026 drawdown, and the result is reported as-is.

## Reproduce

From the repository root:

```sh
# 1. fetch the data (public endpoint, no keys)
python3 examples/community/ar3lwn560-glitch-capitulation-range-reclaim/fetch-data.py okx-btcusdt-4h.csv

# 2. instruments + import
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file okx-btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider \
  --timestamp-format unix_ms

# 3. validate, then backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ar3lwn560-glitch-capitulation-range-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ar3lwn560-glitch-capitulation-range-reclaim/backtest.json --output ./reports
```

Validation result: `Capitulation range reclaim: valid (0 warnings)`, with and without `--catalog`.

## Result (engine output, `result.json`)

100,000 USDT cash start, engine default fees/fills (OKX instrument fees from the fetched definitions):

| Figure | Value |
| --- | --- |
| Period | 2024-01-01 → 2026-12-19 (6,503 bars) |
| Orders / positions | 42 / 14 (all closed) |
| Win rate | 35.7% (5 W / 9 L), avg duration ~16.3 h |
| Ending balance | 98,574.23 USDT (**−1.43%**) |
| Fees | 532.51 USDT |
| Max drawdown | 2,243.72 USDT (2.24%) |
| Profit factor | 0.70 |
| Expectancy | −101.84 USDT/trade |

Honest read: as specified, the rule loses money on this window — gross of fees it is still negative (≈ −893 USDT), so this is not only fee drag; a 1.6R target with a 35.7% win rate does not cover the losers, and several climax bars were mid-cascade rather than final capitulation. Neighbourhood checks on the same engine/data (parameter overrides only): `wideAtr=2.2` → −0.54% (10 positions), `stretchPct=-2` → −1.30% (16), `closeLoc=0.65` → −1.46% (12), `wideAtr=1.8` → −2.00% (16), `stretchPct=-4` → −1.94% (11). No neighbourhood tried turns it profitable and none is claimed to. It is submitted as a reproducible, fully-specified research entry with its negative result intact, not as a recommendation to trade it live.

## Files

- `strategy.json` — version 2 strategy document
- `backtest.json` — runnable backtest configuration (paths relative to repo root)
- `result.json` — engine result from the run above
- `fetch-data.py` — regenerates the input CSV from OKX's public endpoint
- `data-checksums.txt` — SHA-256 of the input CSV used for `result.json`
