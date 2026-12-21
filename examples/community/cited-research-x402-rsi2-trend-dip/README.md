# RSI2 trend dip

A dip-buy that only fires while price is above the 200-bar EMA. Entry is RSI(2) below 10, a two-bar panic reading that happens often in an uptrend and rarely at a top. Exits are structural: a stop under the 10-bar swing low offset by two ATRs, a 3R target, and a stop moved to breakeven once the trade is 1R up.

The idea is that a short-term washout inside an uptrend is usually noise, not a reversal, and buying it at a fixed risk is cheap to test. The trend filter is the whole strategy. Without it the same RSI(2) rule buys falling knives in the down blocks of the sample.

## Market and input

BTCUSDT spot on the SIM venue, 1-minute last-price bars. Long only, cash account, no leverage. Taker fee 0.1%, maker 0.1%.

## Rules

- Trend filter: close above EMA(200).
- Trigger: RSI(2) below 10.
- Size: risk 1% of equity, with the stop distance taken from the ATR so size shrinks when the stop is wide.
- Stop: 10-bar swing low minus 2 x ATR(14).
- Target: 3R.
- Trail: after 1R, stop moves to breakeven.
- Time stop: 120 bars.
- One position at a time, entries only when flat.

## Reproduce

The data is generated, not downloaded, so the run needs no subscription. The generator is deterministic.

The instrument definition is written out first because `add-instrument` reads a file. It is the same SIM spot pair the engine's own examples use.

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

Data: 6,000 one-minute bars, 2025-10-09T08:53:20Z to 2025-10-13T12:52:20Z, seed 20261221, generator `gen_bars.py`. Four regimes alternate every 600 bars: drift up, chop, sell-off, drift up.

## Result

From `result.json`, starting balances 100,000 USDT and 1 BTC:

| Figure | Value |
| --- | ---: |
| Orders | 118 |
| Positions closed | 38 |
| Win rate | 52.6% (20 winners, 18 losers) |
| Ending equity | 114,794.08 USDT |
| Realized P&L | +14,794.08 USDT (+14.79%) |
| Commissions | 8,205.74 USDT |
| Max drawdown | 3,242.18 USDT (3.13%) |
| Profit factor | 2.98 |
| Sharpe / Sortino | 14.24 / 88.88 |
| Average trade duration | 1h 11m |

Commissions eat 8,205 USDT of a 14,794 USDT result. At 0.1% per side that is the dominant cost and the reason the parameters should not be tuned further on this sample.

## What this result is not

The sample is synthetic and drifts upward by construction, so a long-only dip buyer is flattered. The numbers show the document runs and the exits behave. They say nothing about live edge. A reviewer who wants a real read should run the same document against a recorded BTCUSDT series, which is the point of shipping the strategy as data: retargeting is one line in `backtest.json`.
