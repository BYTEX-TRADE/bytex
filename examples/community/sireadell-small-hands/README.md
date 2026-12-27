# Small hands

**Result: the entry FAILS. Five of its six pass marks are not met. The submitted rule lost 14.04 % on BTC and 16.12 % on
ETH, and its average trade lost money.** The strategy document and the marks were published in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-small-hands)
before any market data was read for this rule. `strategy.json` has not changed since.

Market: `BTC/USDT` spot on Binance, long only, cash account. Candles: 1 hour. JSON strategy document, no plugin needed.

Bitcoin drops hard in one hour. Who sold? Divide the coins traded in that hour by the number of trades, and you get the
average trade size. If it is unusually small, the fall was made of many little sells, perhaps nervous small holders. If it
is unusually large, someone big wanted out and may not be done. The strategy buys the first kind of fall and leaves the
second alone.

## Rules

| Part | Rule |
| --- | --- |
| Fall | this hour's percent change is at least 2 standard deviations below its 168-hour average |
| Who sold | this hour's average trade size is at least 1 standard deviation below its 168-hour average |
| Entry | both true, flat, 6 bars since the last close: market buy at the hourly close |
| Stop | lowest low of the last 12 bars, this one included, less 0.5 ATR(14) |
| Target | 1.5 times the starting risk |
| Time stop | 24 bars |
| Size | 1 % of balance at risk to the stop, never more than 50 % of balance |

The engine's candle has no place for the number of trades, which Binance publishes in the ninth column of each kline file.
The importer writes a second series, `BINANCE/BTCUSDT-TRADES`, with the same times and prices and the trade count in the
volume field. The strategy only reads it and never sends an order there. It is listed first under `data`, so the count
arrives before the price bar that triggers the decision.

## Results

100,000 USDT to start. The arms use one document and differ only in the two trade size limits.

| Binance spot, January 2020 to December 2025, 0.1 % per fill | BTC trades | BTC average trade | BTC return | ETH trades | ETH average trade | ETH return |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **Small trades (submitted)** | 31 | **-0.661 R** | **-14.04 %** | 40 | -0.391 R | -16.12 % |
| Large trades | 521 | -0.669 R | -97.59 % | 465 | -0.599 R | -97.29 % |
| Any trade size | 923 | -0.623 R | -99.56 % | 917 | -0.570 R | -99.81 % |

| Pass mark, written before any run | Found | Met |
| --- | --- | --- |
| 1. At least 40 closed trades in the submitted arm and in the large arm | 31 and 521 | **no** (the notes call this "cannot tell") |
| 2. Average trade after fees above zero | -0.661 R | **no** |
| 3. Submitted arm beats both other arms | it beats large by 0.008 R and loses to any size by 0.039 R | **no** |
| 4. Marks 2 and 3 hold in 2020 to 2022 and in 2023 to 2025 | -0.509 R, then -0.745 R | **no** |
| 5. Largest fall in equity under 15 % | 14.04 % | yes |
| 6. Sign of mark 3 is the same on ETHUSDT | small minus large +0.208 (BTC +0.008), small minus any +0.178 (BTC -0.039) | **no** |

**What it shows.** In these runs average trade size did not separate falls that bounce from falls that do not. Every arm
lost, on both coins, with an average trade between -0.39 and -0.67 R.

**What it does not show.** The submitted arm has only 31 trades on BTC, below the 40 the marks asked for, so the size
filter itself is not settled either way. Its much smaller loss comes from trading far less, not from better trades.

The full output of the scoring is in `evidence/results/marks.txt`. Independent replay of the submitted run (`check`),
which rebuilds cash and coin from the fills alone:

```text
bars 52577, fills 62, start equity 100000.00, replayed end equity 85959.28 USDT, average exposure 0.3 %
PASS equity curve: 52577 points compared, largest gap 0 USDT
PASS fills inside their candle: 62 of 62
PASS no borrowing: lowest cash 43008.88 USDT, lowest coin 0 BTC
```

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/sireadell-small-hands/strategy.json

# the data: Binance's public archive, each file checked against the SHA-256 published beside it. No account needed.
# Import into an empty folder. Importing the same market twice into one catalog stores its candles twice.
dotnet run --project examples/community/sireadell-small-hands/tool -c Release -- binance --symbol BTCUSDT --from 2020-01 --to 2025-12 --out ./data/small-hands/binance --catalog ./data/small-hands/catalog
dotnet run --project examples/community/sireadell-small-hands/tool -c Release -- binance --symbol BTCUSDT --volume trades --from 2020-01 --to 2025-12 --out ./data/small-hands/binance --catalog ./data/small-hands/catalog
dotnet run --project examples/community/sireadell-small-hands/tool -c Release -- binance --symbol ETHUSDT --from 2020-01 --to 2025-12 --out ./data/small-hands/binance --catalog ./data/small-hands/catalog
dotnet run --project examples/community/sireadell-small-hands/tool -c Release -- binance --symbol ETHUSDT --volume trades --from 2020-01 --to 2025-12 --out ./data/small-hands/binance --catalog ./data/small-hands/catalog

# the submitted run and its replay
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-small-hands/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-small-hands/tool -c Release -- check --result reports/sireadell-small-hands/result.json --catalog ./data/small-hands/catalog --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider

# the three arms on both coins, then the marks
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-small-hands/evidence/arms-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-small-hands/evidence/arms-eth.json
dotnet run --project examples/community/sireadell-small-hands/tool -c Release -- marks --reports ./data/small-hands/reports
```

Each market should give 72 files, 52,577 candles and 15 gaps. Candle fingerprints: BTC `9195141416243dcb...`, BTC trades
`e8eb1a8ac67f6d9f...`, ETH `535f7e4ecbb36ac5...`, ETH trades `b5722a238da5f665...`.

## Files

| Path | What it is |
| --- | --- |
| `strategy.json` | the strategy document |
| `backtest.json`, `result.json` | the submitted run and the Engine's result of it (without indentation, to save space) |
| `evidence/arms-btc.json`, `arms-eth.json` | the three arms. The ETH file holds a copy of the document with the market changed |
| `evidence/results/` | the output of `marks` and `check` |
| `tool/` | `binance` builds the catalog, `check` replays a result, `marks` judges the marks |

## Limits

- **One of nine.** Nine rules were frozen together in that commit before any market run, and all nine were then run. Three met their marks
  (`168-clocks`, `shuffle-test`, `rent-clock`) and six did not, this one among them.
- **Few trades.** 31 in six years on BTC.
- **Large sellers split orders.** A small average size can hide one big seller, which would turn the idea upside down.
- **An average is crude.** A few huge trades can hide thousands of tiny ones.
- **Not checked by hand.** The notes asked for one hour's trade size to be divided by hand and compared with the node's
  value. That was not done.
- Past prices do not promise future ones.

## Nearest entries

| Entry | What it does | How this differs |
| --- | --- | --- |
| #3869 | how far price moved per unit of volume | two hours with equal volume and equal fall look the same to it, however many trades made them |
| #1552 | volume absorption by time of day | total volume, not trade size |
| #2366 | buy and sell pressure from individual trades | asks which side pushed. This asks how big the average trade was |
| #615 | buys after a run of red candles | no view on who sold |
