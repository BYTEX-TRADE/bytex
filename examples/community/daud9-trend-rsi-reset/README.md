# Trend RSI reset (daud9)

Long-only BTC/USDT trend pullback on 60-minute bars.

## Idea
In an uptrend, short dips that exhaust and turn back up are safer entries than
chasing breakouts. The trend filter keeps the strategy out of downtrends, the
RSI reset is the turn signal, and ATR sizing keeps risk constant as volatility
changes.

## Rules
- Trend: close above EMA(50).
- Entry: RSI(14) crosses up through 45 while the trend filter holds. One
  position at a time, market order at the bar close.
- Sizing: risk 1% of balance to the stop, position capped at 25% of balance.
- Exit: stop 2 x ATR(14) below entry, target 3R, time stop after 96 bars.
  No trailing stop, no averaging down, long only.

## Independent simulation (not an Engine result)
Python simulation of exactly these rules on Binance public BTCUSDT 1h klines,
2025-01-01 to 2026-01-01, 8,761 bars, 0.1% fee each side, stop checked before
target inside a bar, starting balance 100,000 USDT:
61 trades, 20 wins, final balance about 100,524 USDT (+0.5%).
Modest and honest: the edge is thin after fees, which is why risk is capped.
Parameter choice came from a small grid (EMA 50/100/200, RSI level 45-55,
stop 1.5-2.5 ATR, target 1.5-3R); neighbours of the chosen point were also
near breakeven, not a single spike.

## Reproduce with the Engine
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/daud9-trend-rsi-reset/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/daud9-trend-rsi-reset/backtest.json --output ./reports
```
Catalog: SIM BTCUSDT 60-minute bars covering the same window.
Engine result (result.json in this folder, run Jan 2 2027, .NET 10.0.405):
63 closed positions, 21 winners (33.3%), 100,000 to 100,261.19 USDT
(+0.26%), fees 3,188.92 USDT, max drawdown 4,618.13 USDT (4.47%),
profit factor 1.02. Close to the independent simulation, same thin edge.

AI disclosure: drafted with AI assistance, rules and simulation run and
checked by the author.
