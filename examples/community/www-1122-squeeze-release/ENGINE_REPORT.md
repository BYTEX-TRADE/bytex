# Engine report (maintainer review follow-up, 2026-12-23)

This is the Bytex engine's own run over the same window as the Python
replica, requested in PR review after the Kraken volume-mapping fix
(volume is field 6 of the Kraken OHLC row, VWAP is field 5; see the
Correction note in `README.md`).

## How it was run

- Engine: `bytex 1.0.1` built from the upstream repository
  (`dotnet build src/Bytex.Cli -c Release`, .NET SDK 10.0.405,
  Ubuntu 24.04 x86_64; `global.json` asks for 10.0.100 with
  `rollForward: latestFeature`).
- Data: `kraken-bars.csv` in this directory — the same 720 Kraken
  XBTUSD 60-minute bars as the replica (2026-11-20T10:00Z to
  2026-12-20T09:00Z), with the corrected volume column, imported as
  SIM BTCUSDT minute/60:

  ```sh
  bytex catalog add-instrument --path ./catalog --file instrument-btcusdt.json
  bytex catalog import-csv -p ./catalog \
    -f examples/community/www-1122-squeeze-release/kraken-bars.csv \
    -k bars -i bx-market:v2/SIM/BTCUSDT \
    --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
    --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume \
    --timestamp-format unix_ms
  # Imported 720 bars for bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider
  ```

  `instrument-btcusdt.json` (in this directory) is the SIM instrument
  definition used: price tick 0.01, size step 0.000001,
  maker/taker fee 0.001 (0.1% per side, matching the replica).
- Validate:

  ```sh
  bytex documents validate \
    --document examples/community/www-1122-squeeze-release/strategy.json \
    --catalog ./catalog
  # Squeeze release momentum: valid (0 warnings)
  ```

  (Also valid without `--catalog`; that run prints an INFO
  `CONTEXT_SKIPPED` line and the same `valid (0 warnings)` verdict.)
- Backtest: `backtest.json` in this directory, starting balance
  100,000 USDT, output to `./reports`. Raw engine output is in
  `engine-result.json` (the engine's `result.json`, renamed so it does
  not overwrite the replica's), `engine-summary.txt`,
  `engine-positions.csv` and `engine-fills.csv`.

## Engine figures (same 720 bars)

| Figure | Engine |
| --- | --- |
| Starting balance | 100,000.00 USDT |
| Ending balance | 101,505.85 USDT |
| Net PnL | +1,505.85 USDT (+1.51%) |
| Positions | 8 (8 closed, 0 open; 4 winners, 4 losers, 50.0% win rate) |
| Orders | 27 |
| Fees | 337.90 USDT |
| Max drawdown | 1,627.47 USDT (1.59%) |
| Sharpe / Sortino | 2.21 / 4.22 |
| Profit factor | 1.73 |

Exits: 2 target, 3 stop, 3 time/market (48-bar time stop). Largest
winner +1,530.87 USDT, largest loser -665.09 USDT.

## Why this differs from the Python replica

The replica (`result.json`, `backtest.py`) reports 8 trades,
-768.47 USD, 12.5% win rate on the identical bars. The trade count
coincides; the trades themselves do not. The replica is a deliberately
simple cross-check, not a reimplementation of the engine's fill model:

- **Entry timing/fills.** The replica confirms a cross on bar close
  and fills at the *next bar's open*. The engine fills market orders
  against the signal bar itself with simulated slippage (e.g. first
  entry 2026-11-22T09:00Z at 61,161.70, sizing reference 61,034.50,
  slippage 127.20; the replica's first entry is a day later,
  2026-11-23T06:00Z at 61,593.60). Different entries cascade into
  different stops, targets and exits.
- **Indicator warmup/values.** The replica hand-rolls Wilder ADX/ATR
  and only starts scanning at bar 28; the engine's indicator nodes
  initialize on their own schedule, so early signals differ.
- **Exit handling.** The replica checks stop before target once per
  bar and trails to breakeven on bar highs; the engine manages real
  stop/limit orders intrabar, so target exits the replica never sees
  (2 of them) fill in the engine.

So the two numbers answer different questions: the replica shows the
rules as written on closes; the engine figure above is what the
document actually does in the engine. Neither is presented as a
profit claim — it is one 30-day downtrend sample, and the sign flips
with the fill model, which is itself the honest takeaway.

## AI disclosure

Written with AI assistance; the engine run above was actually executed
and its output files are included as generated.
