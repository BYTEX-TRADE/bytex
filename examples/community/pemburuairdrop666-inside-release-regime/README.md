# Inside-bar release in a rising regime

Long-only BTCUSDT 4h community strategy for the Bytex Open-Source Trading
Engine Hackathon (Community strategy track).

## Idea

An inside bar is a one-bar compression: the previous bar's whole range sits
inside the mother bar before it. Most inside-bar breakouts fail in chop, so
this document only buys the upward release when three regime checks agree that
the market is already trending up. The compression gives a defined trigger;
the regime filter is what keeps the strategy out of range-bound noise. It is
not a parameter change of a shipped example: the trigger is the
`level.prevBar` inside/mother relationship, gated by ADX, EMA position and
EMA slope together.

## Market and timeframe

- Instrument: `bx-market:v2/BINANCE/BTCUSDT` (spot)
- Candles: 4-hour, `last` price, provider source
- Direction: long only, one position at a time (`onlyWhenFlat`)

## Entry (all must hold on the bar close)

1. Previous bar is an inside bar: `prev1.high <= prev2.high` and
   `prev1.low >= prev2.low` (`level.prevBar` with `back: 1` and `back: 2`).
2. Release: current close above the inside bar's high.
3. Trend strength: ADX(14) above 20.
4. Regime position: close above EMA(100).
5. Regime direction: EMA(50) slope over 10 bars above zero.
6. Cooldown: at least 12 bars since the last losing position closed
   (`risk.cooldown`, `afterAnyClose: false`).

## Exit and risk rules

- Stop: 2 x ATR(14) below the fill (`risk.exit`, anchor `entry`).
- Target: 2.5R (2.5 times the entry-to-stop distance).
- Time stop: 120 bars (20 days) if neither stop nor target is hit.
- No trailing stop; the wide ATR stop is the point — tight stops were tested
  and cut the trend continuation this strategy is trying to ride.
- Sizing: 25% of free balance per position (`percentOfBalance`).

Parameters exposed for sweeps: `adxMin` (20), `stopAtr` (2), `targetR` (2.5),
`sizePct` (25).

## Data

Binance Vision public monthly spot klines, BTCUSDT 4h,
2023-01 through 2026-11 (47 monthly zips, 8,580 bars,
2023-01-01T00:00Z to 2026-11-30T20:00Z). The data itself is not
redistributed; `data-checksums.txt` holds the SHA-256 of every monthly zip.

```sh
for y in 2023 2024 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  [ "$y$m" = "202612" ] && continue
  curl -sfLO "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-$y-$m.zip"
done; done
sha256sum -c data-checksums.txt
```

Unzip the monthly CSVs, concatenate the rows in timestamp order into
`btcusdt-4h.csv` with header `timestamp,open,high,low,close,volume`
(the archive timestamps are unix milliseconds; 2025+ files use
microseconds — divide those by 1000). The CSV used for the reported run has
SHA-256 `749ff70d406dddee5df5af43b2649730a7ebb6526db7055779745eb25c3c478e`.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Linux x86_64. From the repository root:

```sh
dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/pemburuairdrop666-inside-release-regime/strategy.json
# Inside-bar release in a rising regime: valid (0 warnings)

dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/pemburuairdrop666-inside-release-regime/instrument.json
dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
# Imported 8580 bars

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/pemburuairdrop666-inside-release-regime/backtest.json \
  --output ./reports
```

`instrument.json` defines the spot instrument with 0.1% maker/taker fees.
Starting balance 100,000 USDT, cash account.

## Result (engine output, `result.json`)

| Figure | Value |
| --- | --- |
| Period | 2023-01-01 to 2026-11-30 (8,580 bars) |
| Orders / positions | 225 / 74 (74 closed, 0 open) |
| Win rate | 44.6% (33 winners, 41 losers) |
| Ending balance | 123,303.28 USDT |
| PnL | +23,303.28 USDT (+23.30%) |
| Fees | 4,114.95 USDT |
| Max drawdown | 8,415.30 USDT (7.49%) |
| Profit factor | 1.71 |
| Sharpe / Sortino | 0.78 / 1.27 |

Rerunning the same config reproduces every figure above exactly
(only the run timestamps in `result.json` differ).

## Honest neighbourhood

The defaults were not picked as the best cell of a sweep. In an independent
local simulator implementing the same rules (signal on close, next-open
entry, stop checked before target, 0.1% fee per side), the surrounding
parameter cells stay profitable: stop 1.75/2.0/2.25 ATR x target 2.0/2.5/3.0R
all returned between +16.6% and +32.6%, ADX minimum 18/20/22 returned
+26.2%/+26.2%/+26.8%, and doubling fees to 0.2% per side still returned
+21.8%. Per calendar year the simulator was positive in 2023, 2024, 2025 and
2026. The simulator's headline (+26.2%, 71 trades) differs from the engine's
(+23.3%, 74 positions) because fill timing and fee handling differ; the
engine numbers above are the ones to check.

Caveats: one instrument, one timeframe, long only, and the 2023-2026 window
contains long BTC uptrends that flatter any long trend filter. This is a
backtest of a document, not a claim about live returns.

## AI disclosure

The strategy document, README and simulator were drafted with AI assistance.
Validation and the backtest above were run for real on the engine commit
named here; the numbers are the engine's own output, checked against
`result.json`.
