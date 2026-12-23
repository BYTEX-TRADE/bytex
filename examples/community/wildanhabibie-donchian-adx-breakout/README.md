# Donchian breakout with ADX trend gate (BTCUSDT 4h)

Long-only community strategy for the DoraHacks Bytex hackathon, community
strategy track. Participant: wildanhabibie.

## Idea

A plain Donchian breakout buys every range escape, including the ones that
immediately fall back into the range. This strategy only buys a close above
the prior 55-bar Donchian upper band when trend strength is already present:
ADX(14) at least 22 and +DI above -DI. The breakout says *where*, the ADX
gate says *whether the move has strength behind it*.

## Rules

- Market / timeframe: Binance spot BTCUSDT, 4-hour candles.
- Entry (all must hold, evaluated at bar close, only when flat):
  - Close crosses above the Donchian(55) upper band computed from completed
    bars only (`excludeCurrent: true`).
  - ADX(14) >= 22.
  - +DI(14) > -DI(14).
- Sizing: 25% of balance per position, capped at 25% (`maxPercentOfBalance`).
  One position at a time.
- Exit (`risk.exit`): stop 2 x ATR(14) below entry, target 2.5R, trail to
  breakeven after 1R, time stop after 90 bars (15 days).

## Data

Binance public archive monthly klines, BTCUSDT 4h, 2023-01 through 2026-11
(47 files, 8,580 bars). Data is not redistributed; `data-checksums.txt`
holds the SHA-256 of every monthly zip used. Download from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-YYYY-MM.zip`,
concatenate the `open_time,open,high,low,close,volume` columns into one CSV
with that header (timestamps in unix milliseconds), then:

```sh
dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file examples/community/wildanhabibie-donchian-adx-breakout/instrument.json
dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
```

`instrument.json` is the BTCUSDT spot definition (tick 0.01, step 0.00001,
maker/taker fee 0.1%) used because the Binance exchangeInfo endpoint was
geo-blocked (HTTP 451) from the machine that produced this run.

## Reproduce

Engine commit `a0e400c`, .NET SDK 10.0.405, Linux x86_64.

```sh
dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/wildanhabibie-donchian-adx-breakout/strategy.json \
  --catalog ./catalog
# Donchian breakout with ADX trend gate (BTCUSDT 4h): valid (0 warnings)

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/wildanhabibie-donchian-adx-breakout/backtest.json \
  --output ./reports
```

## Result (`result.json`, engine output)

100,000 USDT cash account, 0.1% fees, 2023-01-01 to 2026-11-30:

- Orders 210, positions 70 (70 closed, 0 open), win rate 30.0% (21/49)
- Ending balance 107,549.83 USDT (+7.55%), realized PnL +7,549.83 USDT
- Commissions 3,727.74 USDT, max drawdown 5,172.88 USDT (4.69%)
- Profit factor 1.30, Sharpe 0.37, expectancy 107.85 USDT

## Honest parameter neighbourhood

One-parameter neighbours, same data and account (defaults kept at the
classic 55 / 22 / 2.0 rather than the best neighbour, to avoid fitting):

| Change | Positions | Ending balance (USDT) |
| --- | ---: | ---: |
| Donchian 40 | 78 | 108,764.21 |
| Donchian 70 | 68 | 102,776.67 |
| ADX min 18 | 83 | 104,943.11 |
| ADX min 28 | 55 | 98,115.39 |
| ATR stop 1.5 | 77 | 108,346.59 |
| ATR stop 2.5 | 63 | 107,066.76 |

The ADX-28 neighbour loses money: the gate helps only while it still lets
enough breakouts through. Past performance in this backtest is not a
promise of future results.

## AI disclosure

AI tools were used to write the strategy document and this README, as the
hackathon rules allow. Validation and the backtest above were run for real
on the engine commit named here; every figure is from `result.json`.
