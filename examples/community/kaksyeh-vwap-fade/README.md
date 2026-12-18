# VWAP stretch fade (kaksyeh)

Long-only mean reversion on hourly BTCUSDT: buy exhaustion when price
stretches far below the day's volume-weighted average price and buyers
actually show up, then take the return to VWAP and leave.

## The idea

Intraday, the daily VWAP is where the day's volume actually traded. A close
two standard deviations below it means the last hour traded at prices the
day's flow does not support — either informed selling (fade it and lose) or
a liquidity air pocket (fade it and collect the snap back). This strategy
does not try to tell those apart in advance. It waits for evidence: a
bullish engulfing bar while still stretched, which is the first bar where
buyers outbid the previous hour's sellers body-for-body. The target is not
a multiple of risk, it is the mean itself — VWAP — because the thesis is
"price returns to where volume traded", nothing more. If that has not
happened within a day, the thesis has expired with the VWAP it was measured
against, so a 24-bar time stop closes the trade either way.

## Market and timeframe

- Instrument: `bx-market:v2/BINANCE/BTCUSDT`, spot, long only.
- Bars: 1-hour, last price, provider series
  `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`.
- Evaluation: bar close (the document default).

## Entry and exit

Entry, all three on the same hourly close, only when flat:

1. Close below the lower VWAP band: daily VWAP − `bandK` σ, where σ is the
   deviation of price around VWAP over the last `devWindow` bars
   (`level.vwapBands`).
2. The bar is a bullish engulfing bar (`cond.pattern.engulfing`).
3. No losing position closed within the last `cooldownBars` bars
   (`risk.cooldown`) — after a failed fade, the same stretch is not faded
   again immediately.

Exit (`risk.exit`, placed when the position opens):

- Target: the VWAP level at entry (`target.unit = level`,
  `targetLevel = bands:vwap`). It is a resting limit at that price; it does
  not chase VWAP as VWAP moves.
- Stop: the lower band at entry minus `atrMult` × ATR(14)
  (`stop.anchor = level`, offset in ATR). The same computed level
  (band − `atrMult` × ATR, via two `ind.math` nodes) is fed to the order's
  `stop` input so risk-percent sizing measures the real stop distance.
- Time stop: `timeStopBars` bars (24 = one day).
- No trailing: a mean-reversion trade that has reached the mean is done.

## Sizing and risk

- `riskPercent` sizing: risk `riskPct` % (default 1%) of the balance if the
  stop is hit, with a hard ceiling of 25% of balance per position
  (`maxPercentOfBalance`) so a near stop cannot turn "1% risk" into most of
  the account.
- One position at a time (`onlyWhenFlat`, entry/manage phases).
- Fees in the backtest are the instrument's standard spot fees, 0.10% maker
  / 0.10% taker, from the instrument definition below. Market entries and
  stop exits pay taker; the VWAP target rests as a limit.

Parameters (defaults are what the submitted backtest ran; no overrides):

| Parameter | Default | Meaning |
| --- | --- | --- |
| `bandK` | 2 | VWAP band width in σ |
| `devWindow` | 50 | Bars in the deviation window |
| `atrMult` | 1.5 | Stop buffer below the band, in ATR(14) |
| `riskPct` | 1 | Percent of balance risked per trade |
| `cooldownBars` | 6 | Bars with no entry after a losing close |
| `timeStopBars` | 24 | Bars before the position is closed regardless |

## Data

Binance Vision public archive, BTCUSDT spot 1-hour klines, monthly files
2025-01 through 2025-11 (8,016 bars, 2025-01-01 00:00 UTC to
2025-11-30 23:00 UTC). No data files are committed; download the same
archives and verify them against Binance's published checksums:

```sh
mkdir -p data && cd data
for m in 01 02 03 04 05 06 07 08 09 10 11; do
  f="BTCUSDT-1h-2025-$m.zip"
  curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/$f"
  curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/$f.CHECKSUM"
done
sha256sum -c *.CHECKSUM
for z in *.zip; do unzip -o "$z"; done
cd ..
```

SHA-256 of the archives used for the submitted run:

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
```

## Reproduce the run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (bytex 0.11.0).
From the repository root, with the CSVs in `./data` as above:

```sh
cat > btcusdt.json <<'EOF'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/BTCUSDT",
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
EOF

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt.json
for m in 01 02 03 04 05 06 07 08 09 10 11; do
  dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
    --file data/BTCUSDT-1h-2025-$m.csv --kind bars \
    --instrument bx-market:v2/BINANCE/BTCUSDT \
    --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
    --timestamp-format unix_us --no-header \
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
done

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kaksyeh-vwap-fade/strategy.json --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kaksyeh-vwap-fade/backtest.json --output ./reports
```

The backtest config starts with 100,000 USDT cash, no BTC, no parameter
overrides, and the engine's default fill model and seed. The Engine writes
`reports/kaksyeh-vwap-fade-2025/result.json`; the submitted `result.json`
is that file. Rerunning reproduces every figure below exactly (only the
run timestamps and elapsed time in the JSON differ).

## Results (checkable figures, USDT)

From `result.json`, 2025-01-01 to 2025-11-30, 8,016 hourly bars:

- Positions: 5 closed, 0 open. Winners 2, losers 3 (win rate 40%).
- Starting balance 100,000.00 USDT → ending balance 100,107.53 USDT.
- Realized PnL +107.53 USDT (+0.11%); commissions paid 251.35 USDT.
- Maximum drawdown 830.55 USDT (0.82%).
- Profit factor 1.15; expectancy +21.51 USDT per position.
- Average position duration 13 hours.

The five trades (entry → exit, realized PnL in USDT): 2025-02-21 21:00 →
2025-02-22 21:00, +280.79 (time stop); 2025-02-26 20:00 → 2025-02-27
06:00, +556.52 (target); 2025-03-09 18:00 → 21:00, −296.40 (stop); 2025-06-20
19:00 → 2025-06-21 18:00, −212.00 (stop); 2025-07-01 20:00 → 2025-07-02 01:00,
−221.38 (stop). All times UTC.

## Honest limits

- Five trades in eleven months is a very small sample. The 2σ-plus-engulfing
  trigger is deliberately selective, and this backtest does not establish
  an edge; it establishes that the document runs, sizes, stops, targets and
  cools down as described, on real data, reproducibly.
- Sensitivity, same data and config, only `bandK` overridden via
  `parameterOverrides`: `bandK` 1.5 → 10 positions, PnL −1,297.34 USDT,
  profit factor 0.39; `bandK` 2 (submitted) → 5 positions, +107.53 USDT,
  PF 1.15; `bandK` 2.5 → 1 position, +280.79 USDT. The result is fragile
  to the band width and the defaults were chosen as the textbook 2σ before
  running, not picked from this table.
- Long-only spot: in a sustained downtrend the strategy either sits out or
  fades into weakness and stops out, as the March and July trades show.
- Bar-close evaluation with market entries: fills are the simulator's bar
  fills, not tick-level execution. Slippage beyond the fill model is not
  represented.
