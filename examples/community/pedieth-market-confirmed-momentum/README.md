# Market-confirmed ETH momentum

A long-only ETH/USDT spot strategy on daily candles. It follows ETH's own 4-week trend, but only while
the market factor, BTC, is trending up as well. Each trade risks a fixed 2% of the balance on an ATR
stop, so the position is smaller when ETH is volatile and larger when it is calm.

**Read this first:** the core rule (momentum plus volatility-scaled risk) was profitable in all 18
parameter cells on both the tuning period and the holdout. The BTC filter clearly helped on the tuning
period and beat 20 placebo filters there. On the holdout it mostly lowered drawdown and barely changed
returns. All of these results are below, including the weak ones.

## Idea and sources

Three published findings, combined into one rule:

1. **Time-series momentum.** An asset's own past return predicts its next return (Moskowitz, Ooi and
   Pedersen, *Time series momentum*, Journal of Financial Economics, 2012). For crypto, Liu and Tsyvinski
   (*Risks and Returns of Cryptocurrency*, Review of Financial Studies, 2021) find this at horizons of
   one to four weeks. That is why the lookback is 28 days.
2. **One market factor drives most of crypto.** Liu, Tsyvinski and Wu (*Common Risk Factors in
   Cryptocurrency*, Journal of Finance, 2022) show that a market factor explains a large share of coin
   returns. A rally in ETH while the market falls is more often idiosyncratic noise, so this strategy
   trades ETH's trend only while BTC confirms it.
3. **Scale risk by volatility.** Volatility-managed exposure raises risk-adjusted returns (Moreira and
   Muir, *Volatility-Managed Portfolios*, Journal of Finance, 2017). Here this is done per trade: the
   stop is 3.5 × ATR(14) away and the position is sized so the stop costs 2% of the balance.

## Rules

| | |
| --- | --- |
| Market | ETH/USDT spot (Binance), long only, no leverage. BTC/USDT is read only as a signal and never traded. |
| Candles | 1 day, UTC, for both instruments |
| Regime on | ETH ROC(28) > 0 **and** BTC ROC(28) > 0 (`btcFloor` = 0) |
| Entry | Market buy at the daily close where the regime **switches on**, if flat |
| Size | `riskPercent` 2: quantity such that a fill at the stop loses 2% of the free balance; at most 95% of the free balance |
| Stop | Stop-market resting at the venue, 3.5 × ATR(14) below the entry close |
| Trail | From the first close at or above the entry price, the stop follows each close at 3.5 × ATR(14) and never moves down |
| Exit | Market sell at the first close where either ETH ROC(28) or BTC ROC(28) is not above its floor, or the stop |
| Target | None. Momentum trades are left to run. |
| Re-entry | Only on the next switch-on. After a stop-out the regime must turn off and on again (one trade per momentum episode). |
| Exposure | One position at a time, no averaging, no pyramiding |

Two engine details that the numbers depend on. Both are checked by `verify.py`:

- **BTC is read as of the previous close.** The document is evaluated when the ETH candle closes. The
  BTC candle stamped with the same close time is delivered after it, so the filter sees BTC's momentum
  one day old. This never looks ahead. It is the conservative direction.
- **Keep ETH first in `data`.** In a run from an unpinned catalog, the engine delivers candles with
  the same timestamp in the order of the `data` entries. With BTC listed first, the filter sees
  same-day BTC, and the full run becomes 124 trades and +67.50% instead of 110 trades and +66.44%.
  For pinned (`catalogRevision`) runs, the engine's own test
  `HistoricalWarmupTests.Simultaneous_active_closes_follow_document_order_while_the_hash_follows_identity`
  expects tied candles in document order, with the primary first. ETH-first matches that, so this
  document should mean the same thing on both paths.
- **Entries are edge-triggered.** `act.order` fires when its trigger turns true, not on every bar it
  stays true. This creates the re-entry rule above. It also stops the strategy from buying straight
  back into a trend that has just knocked it out.

## Reproduce

Engine commit `861579d` (main, after 1.0.3). You need the .NET 10 SDK and Python 3 (standard library only).
Downloads are about 0.5 MB. Run from the repository root:

```sh
P=examples/community/pedieth-market-confirmed-momentum
M=bx-market:v2/BINANCE
K=bx-candle:v2/BINANCE
BX="dotnet run --project src/Bytex.Cli --"

python3 $P/prepare_data.py --out mcm-data

$BX catalog add-instrument --path mcm-data/catalog --file mcm-data/eth-instrument.json
$BX catalog add-instrument --path mcm-data/catalog --file mcm-data/btc-instrument.json
$BX catalog import-csv --path mcm-data/catalog --file mcm-data/ethusdt-1d.csv --kind bars --instrument $M/ETHUSDT --candle-series $K/ETHUSDT/day/1/last/provider --timestamp-format unix_ms
$BX catalog import-csv --path mcm-data/catalog --file mcm-data/btcusdt-1d.csv --kind bars --instrument $M/BTCUSDT --candle-series $K/BTCUSDT/day/1/last/provider --timestamp-format unix_ms

$BX documents validate --document $P/strategy.json --catalog mcm-data/catalog
$BX backtest --config $P/backtest.json --output ./reports          # full run -> reports/mcm-full/result.json
$BX backtest --config $P/periods.json --output ./reports           # tuning, holdout and the three no-filter controls

python3 $P/verify.py --report reports/mcm-full                     # independent check of every order
```

**Data.** Binance's public archive, `data.binance.vision`, monthly ETHUSDT and BTCUSDT `1d` spot klines,
January 2019 to November 2026 (95 files each). The script checks every file against the SHA-256 that
Binance publishes beside it and refuses a series with a missing day. Rows are stamped with the candle's
close time. Expected output:

```
d43a1bf5c141e311f1a3df293f1022bb1218c972d54f039bde73fd04bb11a9ef ethusdt-1d.csv 2891 rows
9a67b4a69e8f69af4c5ef46c453be3b23e8503b3810fba9e775e48bac2a3bbb8 btcusdt-1d.csv 2891 rows
```

**Assumptions** (in `backtest.json`): 100,000 USDT starting cash. 0.1% maker and taker fees. Every
market fill slips one tick against the order (`probSlippage` 1, `fillModelSeed` 7). Candles are walked
open, nearer extreme, farther extreme, close (`barExecution` `ohlcPath`). Any open position is closed at
the end of the run.

Two runs of `backtest.json` gave byte-identical `orders.csv` and `fills.csv`, and identical orders,
fills, positions, trades and equity curves in `result.json`.

## Results

All figures are USDT, after fees and slippage. `result.json` is the engine's output for the full run.

| | Full run | Tuning | Holdout |
| --- | ---: | ---: | ---: |
| Period (UTC closes) | 2019-01-02 to 2026-12-01 | 2019-01-02 to 2024-01-01 | 2024-01-01 to 2026-12-01 |
| Final balance | 166,440.51709688 | 151,308.56143212 | 109,669.79303711 |
| Return | +66.44% | +51.31% | +9.67% |
| Max drawdown | 8.48% (14,307.91) | 6.15% | 8.44% |
| Sharpe (engine) | 0.80 | 0.95 | 0.50 |
| Profit factor | 2.37 | 3.08 | 1.63 |
| Closed trades | 110 | 69 | 39 |
| Win rate | 45.5% | 52.2% | 33.3% |
| Fees paid | 3,872.56 | 2,132.96 | 1,095.93 |
| Time in the market | 41.8% | 43.9% | 37.1% |
| ETH buy and hold, same period | +1,097% | +1,540% | **−27.0%** |

Each period is a separate cold-start run, so the tuning and holdout figures do not add up to the full
run.

Figures to check in the full run: 312 orders and 220 fills. Of the 110 trades, 92 ended on the momentum
exit and 18 on the protective stop. The protective stops were trailed 369 times. The largest single
loss was 2,920.77 USDT, a stop on the trade opened at the 2022-11-05 close. The market gapped through
the stop in the November 2022 crash, so this loss was 2.29% of the balance against a planned 2%. The
largest win was 10,714.33.

This is a risk-controlled sleeve, not a replacement for holding ETH. It risks 2% per trade and is in the
market 42% of the time. In a strong bull market it earns far less than buy and hold. In 2024–2026, when
ETH fell 27%, it made money.

### Does the BTC filter add anything?

`btcFloor` = −100 switches the filter off, because a 28-day rate of change can never be −100% or lower.
Everything else stays the same. These runs are the last three entries in `periods.json`.

| | Tuning, filter | Tuning, no filter | Holdout, filter | Holdout, no filter |
| --- | ---: | ---: | ---: | ---: |
| Return | +51.31% | +48.40% | +9.67% | +9.92% |
| Max drawdown | 6.15% | 7.11% | 8.44% | 9.41% |
| Profit factor | 3.08 | 2.82 | 1.63 | 1.62 |
| Trades | 69 | 77 | 39 | 43 |

**Placebo test.** A filter that blocks trades at random also changes the numbers, simply by trading
less. To separate that from real information, `placebo.py` builds 20 fake BTC series (seed 20261231).
Each one is BTC's own candles cut into 30-day blocks and shuffled in time. That keeps BTC's volatility
and its trends inside each block, but breaks any link to what ETH is doing on the same day. The strategy
runs unchanged against each fake.

| How many of 20 placebos did at least as well as real BTC | Tuning | Holdout | Full |
| --- | ---: | ---: | ---: |
| Return | **0** | 5 | 1 |
| Profit factor | 1 | 8 | 3 |
| Sharpe | 2 | 8 | 3 |
| Max drawdown (lower or equal) | 7 | 19 | 18 |

On the tuning period, real BTC beat every placebo on return. In the holdout its edge is weak: it beats 15
of the 20 placebos on return, and lands around the middle on profit factor and Sharpe. The placebos have lower
drawdowns because a random filter keeps the strategy out of the market more often. My reading: the
market filter carries real information, but less in 2024–2026 than before. The core momentum and sizing
rule does not depend on it.

```sh
python3 $P/placebo.py --out mcm-placebo     # 20 series + mcm-placebo/placebo.json
for n in $(seq -w 1 20); do
  d=mcm-placebo/placebo-$n
  $BX catalog add-instrument --path $d/catalog --file mcm-data/eth-instrument.json
  $BX catalog add-instrument --path $d/catalog --file mcm-data/btc-instrument.json
  $BX catalog import-csv --path $d/catalog --file mcm-data/ethusdt-1d.csv --kind bars --instrument $M/ETHUSDT --candle-series $K/ETHUSDT/day/1/last/provider --timestamp-format unix_ms
  $BX catalog import-csv --path $d/catalog --file $d/btcusdt-1d.csv --kind bars --instrument $M/BTCUSDT --candle-series $K/BTCUSDT/day/1/last/provider --timestamp-format unix_ms
done
$BX backtest --config mcm-placebo/placebo.json --output ./reports
```

### How the parameters were chosen

The split was fixed in advance: tuning 2019–2023, holdout 2024-01-01 to 2026-11-30. The submitted values
(lookback 28, stop 3.5 ATR) are the **middle** of a 3 × 3 grid, not its best cell. 28 days was chosen
from the literature above before any run. `make_grid.py` writes all 36 runs. Each cell shows return /
max drawdown / profit factor / trades:

| Lookback | Stop (ATR) | Tuning, filter | Tuning, no filter | Holdout, filter | Holdout, no filter |
| ---: | ---: | --- | --- | --- | --- |
| 14 | 2.5 | +70.2% / 7.7% / 2.59 / 91 | +66.1% / 8.7% / 2.19 / 106 | +16.2% / 8.9% / 1.51 / 62 | +14.7% / 10.0% / 1.48 / 63 |
| 14 | 3.5 | +53.7% / 6.7% / 2.78 / 91 | +47.1% / 7.2% / 2.24 / 106 | +13.4% / 7.8% / 1.59 / 62 | +13.6% / 8.6% / 1.61 / 63 |
| 14 | 5 | +41.8% / 4.8% / 3.04 / 91 | +40.5% / 5.1% / 2.51 / 106 | +9.4% / 5.0% / 1.61 / 62 | +9.5% / 5.6% / 1.62 / 63 |
| 28 | 2.5 | +76.1% / 6.3% / 3.35 / 69 | +75.9% / 8.8% / 2.87 / 77 | +10.4% / 8.9% / 1.50 / 39 | +10.7% / 10.1% / 1.50 / 43 |
| **28** | **3.5** | **+51.3% / 6.2% / 3.08 / 69** | +48.4% / 7.1% / 2.82 / 77 | **+9.7% / 8.4% / 1.63 / 39** | +9.9% / 9.4% / 1.62 / 43 |
| 28 | 5 | +46.3% / 4.6% / 3.54 / 69 | +39.4% / 6.8% / 2.91 / 77 | +6.0% / 7.3% / 1.58 / 39 | +5.8% / 8.0% / 1.54 / 43 |
| 56 | 2.5 | +45.4% / 7.3% / 3.68 / 36 | +21.9% / 8.5% / 2.19 / 36 | +5.0% / 10.1% / 1.38 / 30 | +6.6% / 8.2% / 1.67 / 24 |
| 56 | 3.5 | +47.8% / 6.4% / 5.16 / 36 | +34.6% / 7.6% / 3.45 / 36 | +11.9% / 8.3% / 2.24 / 30 | +11.4% / 7.4% / 2.51 / 24 |
| 56 | 5 | +45.6% / 10.8% / 6.64 / 36 | +36.1% / 13.8% / 4.18 / 36 | +5.3% / 6.9% / 1.74 / 30 | +5.7% / 6.7% / 1.92 / 24 |

- All 36 runs are profitable.
- On the tuning period the filter improved profit factor and drawdown in all 9 cells.
- On the holdout the filter lowered drawdown in all six cells with lookback 14 or 28. At lookback 56 it
  did not. Its effect on holdout return is within ±1.6 points everywhere.

**What I tested and dropped:** a "momentum crash" brake that blocks entries when ATR is far above its
90-day average (after Daniel and Moskowitz, *Momentum crashes*, 2016). In a pandas screen of BTC on the
tuning years it lowered returns in all 9 cells, so it is not in the strategy. In crypto, the volatile
stretches are where the trends pay.

**What the holdout has seen:** before the engine runs, an exploratory pandas screen of always-in
momentum rules printed figures for 2024–2026 as well as 2019–2023. So the holdout was not completely
unseen when the rule was designed. No parameter was changed after the engine holdout run.

## Independent check: `verify.py`

`verify.py` re-implements the rule from the raw CSV files with Python's `decimal` module (ROC, Wilder
ATR, the regime, the switch-on, the trailing stop). It then checks every order in an engine
`result.json`:

1. every entry came on a regime switch-on while flat, and no switch-on while flat was skipped;
2. every momentum exit came on a close where the regime was off;
3. every stop started at 3.5 × ATR below the entry close and ended at the level the trail rule implies;
4. every filled stop sits on a candle whose low reached its trigger.

It passes with 0 problems on all 66 runs reported here: the full run, the tuning and holdout runs, the
three no-filter controls (`--btc-floor -100`), and the 60 placebo runs
(`--btc mcm-placebo/placebo-NN/btcusdt-1d.csv`). For the full run it checks 110 entries, 92 momentum
exits, 110 stops with 369 trail moves, and 18 stop fills.

## Known limits

- 39 holdout trades is a small sample. The holdout profit factor of 1.63 comes with a 33% win rate, so
  a few large trends carry the result.
- The momentum exit is decided at the daily close. Between closes, only the resting stop protects the
  position. A gap can go through the stop, as in November 2022.
- A loss can exceed 2% of the balance. Fees, slippage and gaps come on top of the planned risk.
- The daily regime can flip back and forth near zero. Several trades in the log last one or two days.
  Each such whipsaw costs two fees and a small loss.
- Spot only, so the strategy sits in cash during downtrends. It does not short.
- The BTC filter reads the previous close (see Rules). A host that delivers both candles before
  evaluating would see BTC one day fresher. The BTC-first run above shows how much that changes.

Not investment advice.
