# Survivorship filter

Most backtests only ever meet the markets that survived. This strategy turns
that bias into an entry rule: **only buy ground that has demonstrably stayed
alive, and leave when it dies.**

## The idea

A market whose traded volume has collapsed is not cheap, it is dead — there is
nobody left to sell to. So before any trend signal is allowed to act, the
market must prove it is still alive:

- **Alive bar** — the z-score of hourly volume over the trailing 96 bars is
  above −1 (volume has not collapsed relative to its own recent history).
  Z-score rather than a raw volume threshold, so the rule is scale-free and
  ports across instruments.
- **Survived** — 48 consecutive alive bars (two full days on the hourly
  series). One quiet hour resets the clock.
- **Entry** — price crosses above its 200-bar EMA *while* the survival
  condition holds. A cross that happens in dead ground is ignored, however
  good it looks.
- **Exit** — whichever comes first:
  - volume death: volume z-score below −1 for 6 consecutive bars;
  - trend death: price crosses back below the 200-bar EMA;
  - a protective stop 2.5 ATR(14) below entry.
  - There is no profit target. The position lives while the market does.
- **Sizing** — risk 1% of equity to the stop, with notional capped at 25% of
  equity so a near stop cannot quietly become the whole account.

Market: Binance BTCUSDT spot, 1-hour bars. Long only, one position at a time.

## Why this is not just an EMA cross with extra steps

The ablation below is the point of the submission. Same trend, same stop, same
exits, with only the survivorship gate removed, the strategy trades far more
often and loses more. The filter's contribution is the trades it refuses.

## Engine backtest

`result.json` in this directory is the Engine's own output (Engine commit
`a0e400c3438e29dd0839bca6b081491c097606b2`), reproduced by the commands
below; a rerun produced identical figures. Headline: 100,000 USDT start,
ending **89,999.95 USDT (−10.00%)**, 82 closed positions, win rate 9.8%,
max drawdown 11,283.19 USDT (11.14%), fees 3,898.52 USDT.

The table below is the independent Python reference implementation of the
same rules (signal on bar close, fill at next bar open, 0.10% taker fee per
side, no slippage modelled), kept because it carries the ablation. It
differs from the Engine in fill details (108 vs 82 trades); the direction
and magnitude agree.

Data: Binance BTCUSDT 1h klines, 9,600 bars, 2025-11-13 02:00 UTC to
2026-12-18 01:00 UTC, from the public `data-api.binance.vision` klines
endpoint. CSV SHA-256:
`83a19f97a05253369a4fac2bcd2161a113d13d156e336485aa00da11d17c5fab`.
Starting equity 100,000 USDT. This window is a severe downtrend
(buy-and-hold −45.1%), which is stated rather than hidden: a long-only trend
strategy losing money here is the honest result.

| | Survivorship filter | Ablation (no filter) |
| --- | ---: | ---: |
| Ending equity (USDT) | 89,699.11 | 86,984.31 |
| Net PnL (USDT) | −10,300.89 | −13,015.69 |
| Return | −10.30% | −13.02% |
| Trades | 108 | 174 |
| Win rate | 11.1% | 10.9% |
| Max drawdown | 11,609.04 USDT (11.46%) | 13,729.66 USDT (13.63%) |
| Exits | 98 trend, 10 stop | 155 trend, 18 stop, 1 volume-death |

Reading it plainly: the strategy loses money in this window either way. The
filter cuts roughly a third of the trades, and with them about a fifth of the
loss and drawdown. That is the claim — survivorship as a refusal rule — not
that this is a profitable system. Two further honest notes:

- On BTC, hourly volume z-score is bounded below (minimum −1.53 in this
  window; alive bars are 95.7% of all bars), so the volume-death exit rarely
  fires before the trend exit. The gate does its work at entry, because a
  48-bar unbroken alive run is much rarer than a single alive bar.
- Parameters are round, conventional values (48 bars, 96-bar window, EMA 200,
  2.5 ATR, 1% risk), not the winners of a sweep. A sweep was run only to
  confirm the filter helps across EMA lengths, not to pick the best one.

## Reproduce

Record the Engine commit you run. From the repository root:

```sh
# 1. Get the data (Binance public klines, BTCUSDT 1h) into btcusdt-1h.csv
#    with columns: timestamp,open,high,low,close,volume (timestamp = unix_ms)
# 2. Build the catalog (add the instrument definition first; fetch-instruments
#    from BINANCE also works where the venue is reachable)
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
# 3. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Ayomikun0x-survivorship-filter/strategy.json \
  --catalog ./catalog
# 4. Run the backtest; the Engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Ayomikun0x-survivorship-filter/backtest.json \
  --output ./reports
```

`backtest.json` starts the account at 100,000 USDT with no parameter
overrides, so the document defaults above are what run. Copy the Engine's
`reports/<run-id>/result.json` over `result.json` in this directory and check
that rerunning reproduces its fills, final account value and maximum
drawdown before submitting.

AI disclosure: AI tools were used to draft this strategy document and the
reference implementation; the rules, parameters and reported figures were
checked by running the Engine backtest and the reference implementation described above.
