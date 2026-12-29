# Morning star reversal

Directory: `examples/community/cryptox076-ux-morning-star/`.

## Idea

A morning star is a three-bar candlestick pattern. The first bar is a long bearish bar. The second bar, the star, has a small body and sits low relative to the first bar, which shows the selling stalled. The third bar is bullish and closes back into the upper part of the first bar's body, which shows buyers took back more than half of that decline.

On hourly crypto bars there is no gap between bars, so the classic requirement that the star gaps below the first bar cannot be used. Instead the star is required to have both its open and its close below the midpoint of the first bar's body. The third bar must also close below the first bar's open, so the entry is still inside the recovery rather than after a full reversal.

The entry is decided on the close of the third bar. The stop sits under the star, the bar where selling stalled.

This is not an inside-bar breakout, a swing-low sweep, an oscillator divergence, or a two-bar matched-low pattern. It is a three-bar sequence defined by body sizes and by where the third close lands inside the first body.

## Market and timeframe

- Market: `bx-market:v2/BINANCE/BTCUSDT`, Binance spot, cash account.
- Candles: `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` (1-hour bars).
- Long only.

## Entry

On each closed hourly bar, with bar A two bars back, bar B the previous bar, and bar C the current bar:

1. Bar A is bearish, and its body (open minus close) is at least 0.5% of its close.
2. Bar B has a small body: its close is within 0.25% of its open, in either direction.
3. Bar B's open and bar B's close are both below the midpoint of bar A's body.
4. Bar C is bullish: its close is above its open.
5. Bar C's close is above the midpoint of bar A's body and below bar A's open.
6. `risk.cooldown` allows a new entry only after 12 bars have passed since the last losing position closed.
7. `risk.maxPositions` allows the entry only while this instrument has fewer than 1 open position.
8. `risk.dailyLoss` blocks new entries once the UTC day's realized loss reaches 400 USDT.

When all of these hold and the strategy is flat (`onlyWhenFlat: true`), it buys 0.05 BTC at market.

## Exit, sizing and risk

- Stop: the low of the star bar (the previous bar), moved a further 0.05% away (`risk.exit`, anchor `level`).
- Position size: fixed 0.05 BTC.
- Target: 2R, twice the distance from entry to that stop.
- Trail: once open profit reaches 1R, the stop moves to breakeven.
- Time stop: close the position after 48 bars if neither stop nor target has closed it.
- Cooldown: 12 bars after a losing trade.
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
  --document examples/community/cryptox076-ux-morning-star/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/cryptox076-ux-morning-star/backtest.json \
  --output ./reports
```

The engine writes `reports/morning-star/result.json`. The `result.json` in this directory is that file, unedited.

## Result

`documents validate`: `Morning star reversal: valid (0 warnings)`.

```
Backtest morning-star (BACKTESTER-001)
  Period:      2025-01-01T00:00:00.0000000Z -> 2025-12-31T23:00:00.0000000Z
  Iterations:  8760 in 1.332s
  Orders:      140   Positions: 46 (closed 46, open 0)
  Win rate:    26.1 %   Winners: 12   Losers: 34   Avg duration: 09:31:18.2608695
  [USDT] start 100,000.00  end 99,177.5441005  pnl -822.4558995 (-0.82%)  realized -822.4558995  unrealized 0.00  fees 452.4673995
           max drawdown 1,196.9898245 (1.19%)  sharpe -1.71  sortino -2.22  profit factor 0.51  expectancy -17.88
  [BTC] start 1.00  end 1.00  pnl 0.00 (0.00%)  realized 0.00  unrealized 0.00  fees 0.00
           max drawdown 0.00 (0.00%)  sharpe 0.00  sortino 0.00  profit factor 0.00  expectancy 0.00
```

Figures a reviewer can check in `result.json`:

- Fills: 92. Orders: 140. Positions: 46, all closed.
- Final USDT balance: 99177.5441005 USDT. Net P&L: -822.4558995 USDT (-0.82%). Fees: 452.4673995 USDT.
- Maximum drawdown: 1196.9898245 USDT (1.19%).
- Closed positions by exit reason: 33 stop, 11 target, 2 market (time stop).

The run was repeated. Apart from the wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`), `result.json` was identical.

Honest note: on this 2025 hourly BTC/USDT sample the strategy loses money after fees. Profit is not the claim. The submission is a distinct three-bar reversal rule with a structural stop, a cooldown, and a daily loss limit, plus a reproducible engine result.
