# MFI divergence + engulfing confirmation (BTCUSDT 4h, long only)

DoraHacks hackathon, **Community strategy** track. One original JSON strategy
under `examples/community/hiblueskysky-gif-mfi-divergence-engulfing/`.

## Idea

Most reversal entries fire on the oscillator alone and catch falling knives.
This entry needs two independent witnesses, in sequence:

1. **Arming — bullish MFI divergence.** Price closes at a new low over the
   last 30 bars while MFI(14) does not make a matching low: selling pressure
   is exhausting even as price prints lower. A `flow.latch` arms the setup
   and keeps it armed (reset when the entry phase is re-entered).
2. **Trigger — bullish engulfing bar.** While armed, a bullish engulfing
   candle is the first evidence buyers actually showed up; only then buy.
3. **Cooldown.** After a losing position closes, entries pause 12 bars
   (`risk.cooldown`), so a failed reversal is not immediately re-bought.

## Rules

- Market: BTCUSDT spot, 4-hour candles, long only, one position at a time.
- Entry: armed divergence latch AND bullish engulfing AND cooldown ok,
  market buy, 25% of free USDT balance.
- Exit (`risk.exit`): stop 1.5 × ATR(14) below entry, target 1.8R,
  trail to breakeven after 1R, 60-bar time stop.
- Parameters: `lookback` 30, `atrMult` 1.5, `cooldownBars` 12.

## Data

Binance public spot archive, BTCUSDT 4h monthly klines,
2024-01 → 2026-11 (6,390 bars). `data-checksums.txt` holds the SHA-256 of
each monthly zip as downloaded from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`.
Data itself is not redistributed. Timestamps in the 2026 files are
microseconds; they were normalised to milliseconds before import.
Bars are imported under the SIM instrument so the run needs no venue keys:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 100
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
```

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405.

```sh
dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/hiblueskysky-gif-mfi-divergence-engulfing/strategy.json
# MFI divergence + engulfing confirmation: valid (0 warnings)

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/hiblueskysky-gif-mfi-divergence-engulfing/backtest.json \
  --output ./reports
```

## Result (result.json, engine output)

100,000 USDT start, 2024-01-01 → 2026-11-30, 6,390 bars:

- Orders 232, positions 77 (76 closed, 1 open at the end)
- Win rate 39.5% (30 winners / 46 losers)
- Realised P&L **+9,917.49 USDT**, fees 4,171.91 USDT
- Max drawdown 6,307.55 USDT (5.56%), profit factor 1.47, Sharpe 0.64
- Ending USDT balance 82,431.30 plus 0.46 BTC in the open position

Honest notes: the same-bar version (divergence and engulfing required on
one candle) took zero trades in three years — the latch is what makes the
setup tradable, at the cost of sometimes arming long before the trigger.
Fees are large relative to P&L; this is a research example, not a claim of
live profitability.

AI disclosure: AI tools helped design the strategy document and this
README; validation and backtest were run for real on the data above.
No exchange keys, no live trading.

Participant: hiblueskysky-gif
