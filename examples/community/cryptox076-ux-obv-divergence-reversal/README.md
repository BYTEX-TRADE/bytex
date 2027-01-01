# OBV bullish divergence reversal

Directory: `examples/community/cryptox076-ux-obv-divergence-reversal/`.

## Idea

On-balance volume adds volume on up closes and subtracts it on down closes. A bullish divergence is a close that makes a new low over the lookback while OBV does not make a new low. Price is lower, but the volume balance is not confirming that low.

The divergence alone is not the entry. On this hourly series, a bullish engulfing candle did not occur on the same bar as that divergence, so the strategy arms a short window and waits for a later confirmation: a bullish bar that closes above the previous bar's high. The entry is also limited to closes still below the 100-period EMA, so the buy is a rebound from a stretched decline rather than a continuation already above the slow average.

This is not a band-touch mean reversion and not a swing-low sweep. The setup is a disagreement between price and OBV, followed by a separate confirmation bar.

## Market and timeframe

- Market: `bx-market:v2/BINANCE/BTCUSDT`, Binance spot, cash account.
- Candles: `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` (1-hour bars).
- Long only.

## Entry

On each closed hourly bar:

1. `cond.pattern.divergence` is bullish when the close is below the lowest close of the previous 24 bars, while OBV is above its lowest value over that same lookback.
2. That divergence sets `flow.latch`. The latch is reset once `cond.time.afterBars` says 6 bars have passed since the latest divergence. While the latch is on, the divergence is still armed.
3. Confirmation: the current close is above the previous bar's high, and the current close is above the current open.
4. Stretch filter: the current close is below EMA(100).
5. `risk.cooldown` allows a new entry only after 8 bars have passed since the last losing position closed.
6. `risk.maxPositions` allows the entry only while this instrument has fewer than 1 open position.
7. `risk.dailyLoss` blocks new entries once the UTC day's realized loss reaches 400 USDT.

When all of these hold and the strategy is flat (`onlyWhenFlat: true`), it buys 0.05 BTC at market.

## Exit, sizing and risk

- Position size: fixed 0.05 BTC.
- Stop: 1.8 × ATR(14) below the entry.
- Target: 2R.
- Trail: once open profit reaches 1R, the stop moves to breakeven.
- Time stop: close the position after 36 bars if neither stop nor target has closed it.
- Cooldown: 8 bars after a losing trade.
- Daily loss limit: 400 USDT realized loss per UTC day.
- At most one open position on the instrument.

## Data

Real Binance spot BTC/USDT 1-hour klines for calendar year 2025, from the public archive `https://data.binance.vision`. The twelve monthly files are concatenated in month order into one CSV of 8,760 bars, with no header. Timestamps are Unix microseconds. The period is 2025-01-01 00:00 UTC through 2025-12-31 23:00 UTC, and the hourly spacing has no gaps.

From the repository root:

```sh
mkdir -p ./data/binance
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  curl -fsSL -o "./data/binance/BTCUSDT-1h-2025-$m.zip" \
    "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-$m.zip"
  unzip -p "./data/binance/BTCUSDT-1h-2025-$m.zip" >> ./data/binance/BTCUSDT-1h-2025.csv
done

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments -p ./catalog --venue BINANCE --quote USDT

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  -p ./catalog \
  -f ./data/binance/BTCUSDT-1h-2025.csv \
  -k bars \
  -i bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5 \
  --timestamp-format unix_us
```

SHA-256 of the concatenated CSV used for the submitted result:

```
3139247e538806682ffee6a2bcdf497a78e74dac10a4ede8f0189ac3df710271  BTCUSDT-1h-2025.csv
```

SHA-256 of the monthly zip files, January through December 2025:

```
e7f2aaa5396a8062a57ab29ce9fab2d76b2c84ec58815d4ab7b3fe16f78c7118  BTCUSDT-1h-2025-01.zip
7420f55c93f61d7e734fc9d2507c7f2fcb5eaf48112277cecd241d4e1dbf3bd5  BTCUSDT-1h-2025-02.zip
b5ae8bb57e5e526c2050c9f8229b723871a5af47d80c53453abf61847a5f3aa6  BTCUSDT-1h-2025-03.zip
bbec48ed5f7b603bbceff943ad0dccd3c29cae6d14161bcd2eabc9f762ff0a35  BTCUSDT-1h-2025-04.zip
da6213bf4c57ea60faed3ef1f6a0ecb87f22ca7a3a67614604cf44d2d6b265fe  BTCUSDT-1h-2025-05.zip
d0760943538f48032dd066401e53f46bbf4868e6545929678e23bcdee032a5e8  BTCUSDT-1h-2025-06.zip
487738ee596380eaad32a2a93c75d17e1ebdd165a9b544c0e44be36079f5c02e  BTCUSDT-1h-2025-07.zip
a99ec5bac64333fb521b2ab1bac5e8387eede6413cc7841656a02be95613c64f  BTCUSDT-1h-2025-08.zip
b0ad5b54097f6adb440d07204fd215dae9b224fb73569fd4309a55c9234d46b3  BTCUSDT-1h-2025-09.zip
5426b1b48905963d50e11d1243910b5fa05a89c9a2003bcd5082561d352a2123  BTCUSDT-1h-2025-10.zip
1f28f02e33e1f19e5163cd45b67c07b3b75870e78dbbf9f861d1348ca372d942  BTCUSDT-1h-2025-11.zip
d546c6e44b443e34cef5122043c5cdd3b9c76980e23cc408dafd9f6f76d65c05  BTCUSDT-1h-2025-12.zip
```

SHA-256 of the imported catalog bar files:

```
7afd39c82a5da561feb56c20a8c8e827caf0b21716eeeb13bd6db792c306b9ae  catalog/bars/bx-candle%3Av2%2FBINANCE%2FBTCUSDT%2Fhour%2F1%2Flast%2Fprovider/commits/71382e22948e44bcb747c2bf34155bf6.json
b29bb95bde340b29a906fafe17d9990afe61cb90f10f58b24540b5a39f008933  catalog/bars/bx-candle%3Av2%2FBINANCE%2FBTCUSDT%2Fhour%2F1%2Flast%2Fprovider/segments/e28e79c38dbf42feb08b484ee9d96f13.parquet
```

The instrument definition is the Binance spot BTCUSDT record written by `catalog fetch-instruments`. Its stored timestamps are the download time, so its file hash is not a stable identifier of the bars. The bar checksums above are the dataset identity.

Engine: commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (Engine 1.0.1), `bytex 1.0.1`, .NET SDK 10.0.405.

Account: cash, netting, starting balances 100,000 USDT and 1 BTC. Fill model: `barExecution: ohlcPath`. Instrument taker fee recorded on the Binance spot definition is 0.10%. No parameter overrides and no extra seed in `backtest.json`.


## Commands

From the repository root, after the catalog above has been prepared:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/cryptox076-ux-obv-divergence-reversal/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/cryptox076-ux-obv-divergence-reversal/backtest.json \
  --output ./reports
```

The engine writes `reports/obv-divergence-reversal/result.json`. The `result.json` in this directory is that file, unedited.

## Result

`documents validate`: `OBV bullish divergence reversal: valid (0 warnings)`.

```
Backtest obv-divergence-reversal (BACKTESTER-001)
  Period:      2025-01-01T00:00:00.0000000Z -> 2025-12-31T23:00:00.0000000Z
  Iterations:  8760
  Orders:      247   Positions: 79 (closed 79, open 0)
  Win rate:    35.4 %   Winners: 28   Losers: 51   Avg duration: 13:30:22.7848101
  [USDT] start 100,000.00  end 99,477.9639395  pnl -522.0360605 (-0.52%)  realized -522.0360605  unrealized 0.00  fees 802.4625605
           max drawdown 1,481.648674 (1.47%)  sharpe -0.55  sortino -0.85  profit factor 0.84  expectancy -6.61
```

Figures a reviewer can check in `result.json`:

- Fills: 158. Orders: 247. Positions: 79, all closed.
- Final USDT balance: 99,477.9639395 USDT. Net P&L: -522.0360605 USDT (-0.52%). Fees: 802.4625605 USDT.
- Maximum drawdown: 1,481.648674 USDT (1.47%).
- Closed positions by exit reason: 49 stop, 20 target, 10 market (time stop).

The run was repeated. Apart from the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`), `result.json` was identical.

Honest note: on this 2025 hourly BTC/USDT sample the strategy loses money after fees. Profit is not the claim. The submission is a divergence-then-confirmation rule with an ATR stop, a breakeven trail, a cooldown, and a daily loss limit, plus a reproducible engine result.
