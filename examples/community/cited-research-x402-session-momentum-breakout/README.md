# Session momentum breakout

A breakout that only trades during the part of the UTC day when crypto volume is highest, and refuses to hold overnight. Buy a close above the high of the last 120 minutes. Stop under the low of that range less two ATRs. Take 2R. Close whatever is left at 16:00 UTC.

The time box is the idea, not decoration. Breakouts in a thin hour are mostly noise, and a position carried through the Asian session pays for a move that already finished.

## Market and input

BTCUSDT spot on the SIM venue, 1-minute last-price bars. Long only, cash account, no leverage. Taker and maker fee 0.1%.

## Rules

- Trading window: entries only between 00:30 and 16:00 UTC.
- Trigger: close above the high of the last 120 completed bars.
- Size: 1% risk per trade, size derived from the stop distance.
- Stop: low of the 120-bar range minus 2 x ATR(14).
- Target: 2R.
- Trail: stop moves to breakeven after 1R.
- Forced exit: position closed at 16:00 UTC, win or lose.
- One position at a time.

## Reproduce

Data is generated locally and the generator is deterministic, so no market subscription is needed. The series is built to end at 20:00 UTC on the last day, which leaves the forced 16:00 exit room to fill before the data stops.

```sh
cat > btcusdt.json <<'JSON'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/SIM/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "pricePrecision": 2,
  "sizePrecision": 5,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.00001",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
JSON

python3 gen_bars.py bars.csv

bytex catalog add-instrument --path ./catalog --file btcusdt.json
bytex catalog import-csv --path ./catalog --file bars.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider \
  --timestamp-format unix_ms

bytex documents validate --document strategy.json
bytex backtest --config backtest.json --output ./reports
```

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK 10.0.405.

Data: 6,000 one-minute bars, 2025-10-09T16:01:00Z to 2025-10-13T20:00:00Z, seed 20261221, generator `gen_bars.py`.

## Result

From `result.json`, starting balances 100,000 USDT and 1 BTC:

| Figure | Value |
| --- | ---: |
| Orders | 27 |
| Positions closed | 8 |
| Win rate | 87.5% (7 winners, 1 loser) |
| Ending equity | 110,102.09 USDT |
| Realized P&L | +10,102.09 USDT (+10.10%) |
| Commissions | 437.94 USDT |
| Max drawdown | 2,258.93 USDT (2.24%) |
| Profit factor | 9.20 |
| Sharpe / Sortino | 10.12 / 57.06 |
| Average trade duration | 5h 51m |

## What this result is not

Eight trades. That is too few to read a win rate from, and the sample drifts upward by construction. The figures show the document runs, the forced exit fires and the position count closes at zero. They are not evidence of edge on real BTCUSDT data.
