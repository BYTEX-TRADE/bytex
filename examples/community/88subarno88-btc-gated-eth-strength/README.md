# BTC-gated ETH relative strength

Holds ETH only while ETH is gaining on BTC **and** BTC itself is in an uptrend. The strategy reads two markets and
trades one: BTC never gets an order.

ETH tends to outrun BTC in spells, and those spells are worth more when the whole market is rising than when ETH is
merely falling more slowly. So the document asks two separate questions, *is ETH the stronger of the two?* and *is the
leader going up?*, and is in the market only while both answers are yes.

| | |
|---|---|
| Traded market | `bx-market:v2/BINANCE/ETHUSDT`, spot, long only |
| Read-only market | `bx-market:v2/BINANCE/BTCUSDT`, spot |
| Timeframe | 4-hour candles on both, evaluated when the ETH candle closes |
| Format | version 2 strategy document, no C# |

## Rules

**Readings**

- *Strength*: the ETH/BTC price ratio, compared with itself 84 candles (14 days) ago.
- *Regime*: the BTC close against its 300-candle (50-day) EMA.
- A reading counts only after it has held for 6 candles in a row (one day). This is what keeps the strategy from
  trading every wobble around the line.

**Entry**: buy ETH at market when strength is positive and BTC is above its average, both held for 6 candles.

**Exit**, whichever comes first:

- strength has been negative for 6 candles;
- BTC has been below its average for 6 candles;
- the protective stop is hit.

After a stop, the entry condition has to switch off and on again before the next buy, so the strategy does not walk
straight back into the move that stopped it.

**Sizing and risk**

- Each trade risks 1% of the free USDT balance between the entry and the stop.
- The stop rests at the venue, 4 × ATR(42) below the fill. It is not moved, and there is no profit target.
- A position never takes more than 50% of the free balance.
- One position at a time, no leverage, no adding to a position.

## Run it

Engine release `v1.0.1` (commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`), .NET SDK 10.0.405. From the repository root:

```sh
# 1. Download the candles (public, no key) and check them. Needs Python 3, nothing to install.
python3 examples/community/88subarno88-btc-gated-eth-strength/fetch_data.py ./data/btc-eth-4h

# 2. Build the catalog.
for symbol in BTCUSDT ETHUSDT; do
  dotnet run --project src/Bytex.Cli -- catalog add-instrument \
    --path ./data/btc-eth-4h/catalog --file ./data/btc-eth-4h/$symbol.json
  dotnet run --project src/Bytex.Cli -- catalog import-csv \
    --path ./data/btc-eth-4h/catalog --file ./data/btc-eth-4h/$symbol-4h.csv --kind bars \
    --instrument bx-market:v2/BINANCE/$symbol \
    --candle-series bx-candle:v2/BINANCE/$symbol/hour/4/last/provider \
    --timestamp-format unix_ms
done

# 3. Validate.
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/88subarno88-btc-gated-eth-strength/strategy.json \
  --catalog ./data/btc-eth-4h/catalog

# 4. Backtest. Writes reports/btc-gated-eth-strength/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/88subarno88-btc-gated-eth-strength/backtest.json --output ./reports
```

Validation answers `valid (0 warnings)`. Two runs give the same `result.json` apart from `runStarted`, `runFinished`
and `elapsedSeconds`.

### Data

Binance's public archive, `https://data.binance.vision/data/spot/monthly/klines/<symbol>/4h/`, 36 monthly files per
symbol, January 2023 to December 2025. The script checks each file against the checksum Binance publishes, stamps each
candle with its closing time, and checks the finished CSV:

| File | Candles | SHA-256 |
|---|---:|---|
| `BTCUSDT-4h.csv` | 6,576 | `ceb4d2af21e330eb4782745f2c2b715f22147bcec833e67de87218e0fa005586` |
| `ETHUSDT-4h.csv` | 6,576 | `520e29d329acfd57dd42a3fc8db1c0b780f3bf43ea972a3fd3fde516e0dcd9d5` |

The script also writes the two instrument definitions, so the run does not depend on what the venue's API says today.

### Assumptions

- 100,000 USDT cash account, 0.1% fee on every fill.
- Market orders fill halfway from the candle close to its high for a buy, or to its low for a sell. This is how Engine
  1.0.1 prices them, not a setting in `backtest.json`.
- Bar path `ohlcPath`, and the engine's default cap of 10% of a candle's volume, which no fill reached.
- No parameter overrides and no seed: nothing in the run is random.

## Result, 2023 to 2025

The first version of this entry reported +10.46% on Engine 0.11.0, which filled market orders at the candle close. The
strategy and the data are unchanged; the figures below are from 1.0.1.

| Figure (`result.json`) | Value |
|---|---:|
| Ending balance | 107,269.37 USDT |
| Net profit | +7,269.37 USDT (+7.27%) |
| Maximum drawdown | 3,929.34 USDT (3.74%) |
| Fees paid | 1,005.94 USDT |
| Orders | 86 |
| Closed positions | 31 (12 won, 19 lost) |
| Profit factor | 1.58 |
| Sharpe / Sortino | 0.46 / 0.72 |

The strategy was holding ETH for about 20% of the time, with 11,000 to 26,000 USDT in each position.

These three years were not used to design it. The rules and the default values were chosen first and checked on 2020
to 2022, and 2023 to 2025 was then run without changing anything.

| | 2020 to 2022 | 2023 to 2025 |
|---|---:|---:|
| Return | +14.2% | +7.3% |
| Maximum drawdown | 9.0% | 3.7% |
| Closed positions | 35 | 31 |

Moving one parameter at a time over 2023 to 2025:

| Change | Return | Maximum drawdown |
|---|---:|---:|
| None (submitted) | +7.3% | 3.7% |
| EMA 200 | +8.9% | 3.8% |
| EMA 400 | +6.2% | 4.7% |
| Lookback 42 | -1.0% | 7.6% |
| Lookback 126 | +9.7% | 6.9% |
| Confirmation 1 | -5.3% | 11.4% |
| Confirmation 12 | +9.4% | 6.2% |
| Stop 3 ATR | +11.5% | 4.9% |
| Stop 6 ATR | +4.5% | 2.8% |

Six of the eight stayed profitable. The two that lost money are the ones that trade most often.

## What the result does not show

- **The BTC filter does most of the work.** With one half of the rule removed, over 2023 to 2025:

  | Version | Return | Maximum drawdown |
  |---|---:|---:|
  | Both conditions (submitted) | +7.3% | 3.7% |
  | BTC regime only | +27.0% | 7.9% |
  | Relative strength only | -2.7% | 8.5% |

  Asking for ETH strength as well halves the drawdown and gives up nearly three quarters of the return.
- **It trails buy and hold.** ETH itself rose about 148% over the period, with a 65% drawdown on the way. This is a
  low-exposure strategy, not a way to beat holding ETH in a rising market.
- **Few trades.** 31 positions is a small sample, and the best one made 5,727 USDT, more than three quarters
  of the net profit.
- **It is sensitive to fill prices.** The engine's fill rule is an estimate, not measured slippage. Moving to 1.0.1,
  where that rule is the main change for this strategy, took the return from +10.5% to +7.3%.

## Two things to know before editing the document

**Edge order decides what is traded.** A node takes its market from the first connected input that has one. `entry` and
`exit` read both markets, so their ETH edges are listed before their BTC edges, and `buy` and `close` act on ETH because
of it. Swap those lines and the orders go to BTC, while the document still validates.

**Data order matters in the backtest.** Both candles close at the same moment, and the engine delivers equal timestamps
in the order of the `data` list. BTC is listed first so that its new candle is in when the ETH candle is evaluated. With
the two swapped, the strategy reads a BTC price that is one candle old and the same period returns +5.3%. A live venue
makes no promise about that order, so expect live decisions to fall between the two.
