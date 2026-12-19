# Value averaging for BTC (buy-only, JSON document)

Weekly BTC buys sized to keep the holdings on a target that grows by 100 USDT a week: more after drops, less after rises, nothing when the holdings are already above target, never more than 300 USDT at once.

**Files.**

- The strategy is `strategy.json`. Its backtest config is `backtest.json` and its result is `result.json`. All three are in this folder, and this is the run to reproduce.
- `benchmark/` holds a separate plain-DCA comparison only.

## The idea

Plain dollar-cost averaging (DCA) spends the same amount every week. Value averaging fixes what the holdings *should be worth* each week and buys whatever closes the gap.

Week k's target is `k × 100 USDT`. A tiny example: if the target is $20 and the holdings are worth $6 after a drop, it buys **$14**. If they were worth $25 after a rise, it would buy nothing.

So it buys more when BTC is cheap and less when it is expensive. This version never sells.

## The rules

| | |
|---|---|
| Market | BTCUSDT spot on Binance (`bx-market:v2/BINANCE/BTCUSDT`), daily candles |
| Period | 2022-01-01 00:00 UTC to 2025-12-31 23:59 UTC: 1,461 daily candles |
| Buy day | The first candle of the period (2022-01-01, a Saturday), then every 7th candle after it: 209 buy days. Each buy is decided at that candle's close. |
| Entry | On buy day k: amount = `k × 100 USDT − BTC held × close` |
| Sizing | A market order for `amount / close` BTC |
| Cap | An amount above **300 USDT** buys exactly 300 USDT |
| Minimum | An amount below **5 USDT** (Binance's minimum order value) buys nothing |
| Exit and risk | No exit and no stop: buy-only. No leverage: spot, cash account. The most one week can spend is 300 USDT. |
| Starting balance | 30,000 USDT and 0 BTC |
| Fees and fills | The engine's defaults: see below |

**Fees and fills.** No fee or fill setting is overridden in `backtest.json`, so the engine's defaults apply:

- The fee is 0.1% of each fill (`takerFee` 0.001 in the instrument definition, Binance's base rate).
- Market orders fill at the close of the candle that placed them, with no slippage. All 259 fills in the two runs are priced at their candle's close.
- `result.json` records the simulation models `bookDepth` and `partialFills`, with `barVolumeShare` 0.10. No fill was cut by it: `boundedFills` is 0.
- Quantities are rounded down to Binance's 0.00001 BTC step.
- The engine stamps a daily candle at its close, 00:00 UTC of the next day. The buy for the 2022-01-01 candle therefore appears in `result.json` at 2022-01-02T00:00Z.

**The benchmark.** `benchmark/` holds plain DCA: 100 USDT on the same 209 buy days, with the same period, balance, fees and fills. It is in its own folder so it can be removed without touching the strategy.

**How the document does it.** `strategy.json` is a version 2.0 strategy document; no C# is needed.

- `flow.timer` (every 7 bars, firing on the first) gives the buy day, and `flow.counter` counts them to get k.
- `ind.math` turns k into the target.
- `risk.exposure` gives the holdings value, BTC held × close. It reads 0 before the first buy; `data.position` would publish nothing while flat.
- `ind.math`, `cond.compare`, `cond.not` and `cond.all` compute the amount and route each buy day to one of three outcomes: cap, buy, or skip.
- There are two `act.order` nodes. `buyCap` buys 300 USDT by notional sizing. `buyVar` buys the computed quantity through its `quantity` input, because a wired quantity replaces the node's sizing, ceiling included. Documents have no "smaller of two numbers" node, so the cap is its own branch.

`documents validate` reports one warning, **`NO_EXIT`** (no stop-loss or exit rule). That is expected: this is a buy-only accumulation strategy, and selling is not part of it.

## Parameters

**Parameters were fixed before the first run and not tuned.** They were committed before any backtest ran: `everyBars` 7, `step` 100, `cap` 300, `minBuy` 5, starting balance 30,000 USDT. Nothing was changed after seeing results.

## Results

Both runs cover 2022-01-01 to 2025-12-31. Amounts are in USDT and holdings are valued at the last close, 87,648.22 USDT per BTC. "Invested" is the price of every fill plus its fee.

**Read this first: the two strategies did not invest the same money.**

- Value averaging invested **8,215.46 USDT**. Plain DCA invested **20,856.81 USDT**, about 2.5 times as much.
- Totals that grow with the money put in are therefore not a like-for-like contest: BTC bought, holdings value, gain in USDT and the whole account.
- The fair per-dollar measures are the **average cost per BTC** and the **gain as a percentage of the USDT invested**.

**Per dollar invested (like for like)**

| | Value averaging | Plain DCA | Which did better |
|---|---:|---:|---|
| Average cost per BTC, fees included | 23,468.73 | 39,138.32 | Value averaging: 40% lower |
| Gain on the USDT invested | +273.47% | +123.94% | Value averaging |

**Totals (they depend on how much was invested, so they are not like for like)**

| | Value averaging | Plain DCA | Note |
|---|---:|---:|---|
| USDT invested, fees included | 8,215.46 | 20,856.81 | DCA invested about 2.5 times as much |
| Buys | 50: 40 at the computed amount, 10 at the 300 cap | 209 | |
| Buy days skipped (amount below 5 USDT) | 159 | 0 | |
| Fees paid | 8.21 | 20.84 | Same 0.1% rate; DCA bought more |
| BTC bought | 0.35006 | 0.53290 | DCA holds more, from more money in |
| Final holdings value | 30,682.14 | 46,707.74 | DCA higher, from more money in |
| Gain in USDT | +22,466.67 | +25,850.92 | DCA higher, from more money in |
| Cash left of the 30,000 | 21,784.54 | 9,143.19 | Value averaging left more cash idle |
| Whole account at the end (cash + BTC) | 52,466.67 (+74.89%) | 55,850.92 (+86.17%) | DCA higher: more of its account was in BTC during the rise |
| Max drawdown of the whole account | 13,973.98 (21.36%) | 20,898.13 (27.78%) | Value averaging lower, mostly because of idle cash (see below) |

**In plain words:**

- Per dollar invested, value averaging did better in this period: it bought BTC 40% cheaper on average.
- It invested far less, so it ended with less BTC, a smaller gain in USDT and a smaller account than DCA.
- These results do not show that either strategy is better overall. They answer different questions.

**Why value averaging stopped buying after 2023-10-14.** BTC's rally pushed the value of the holdings above the target path (`k × 100 USDT`) and kept it there. Because this version only buys, every one of the last 115 buy days came out at zero or less and was skipped. The cash sat idle while DCA kept buying.

What else happened:

- Value averaging made 45 of its 50 buys in 2022, while BTC was falling. All 10 capped buys came between 2022-05-14 and 2022-11-26.
- Of the 159 skips, 158 had an amount of zero or less. One (week 12, 2022-03-19) was 4.02 USDT, under the 5 USDT minimum.
- **Cash never ran out.** No order was rejected, and both runs ended with cash left.

**About the drawdown.** The engine measures drawdown on the whole account, idle cash included. Value averaging kept much more cash uninvested, so its account swung less. Its lower drawdown mostly comes from that idle cash. It is not evidence that the buy rule is safer.

**Checks.**

- Every buy day was checked against the rule from the candle closes and the fills before it: 209 of 209 agree for both runs (`summarize.ps1`).
- Each backtest was run three times. `fills.csv`, `orders.csv` and the other CSV reports matched byte for byte. `result.json` matched byte for byte except three fields, which were excluded from the comparison: `runStarted` and `runFinished` (when the run started and ended) and `elapsedSeconds` (how long it took). They record when the run happened, not what it did, so they change on every run.

Figures to check in `result.json` (USDT unless marked BTC):

| | `result.json` | `benchmark/result.json` |
|---|---:|---:|
| `currencies` USDT `endingBalance` | 21784.53507496 | 9143.18756047 |
| `currencies` BTC `endingBalance` | 0.35006 BTC | 0.53290 BTC |
| `currencies` USDT `totalPnl` | 22466.67096816 | 25850.92399847 |
| `currencies` USDT `maxDrawdown` | 13973.97512800 | 20898.12535482 |
| `fills` | 50 | 209 |
| `positions[0].avgPxOpen` (fees excluded) | 23445.288… | 39099.223… |

## Limitations

- **One asset, one period.** 2022–2025 began with a long fall and ended after a large rise, and value averaging depends heavily on the order of the moves. Another asset or period could reverse every row of the tables.
- **A backtest is not a forecast.** Real orders would fill at slightly different prices than the daily close, and this run assumes no slippage.
- **This is not financial advice.**
- **The limits are today's.** The fee, the 5 USDT minimum and the 0.00001 BTC step are Binance's current values, applied to the whole period. They may not match what applied in 2022.
- **Buy-only.** Classic value averaging also sells when the holdings are far above target; this version never does. Idle cash earns nothing in the backtest.
- **The account figures depend on the 30,000 USDT start.** Return and drawdown of the whole account change with it. The buys do not, as long as the cash lasts.
- **It is not the built-in `act.dca` node.** `act.dca` ("Safety orders") places a ladder of limit orders below an entry fill, each further away and larger than the last, and cancels them when the position closes. It is triggered by price, after an entry. This strategy is triggered by time, buys with market orders, sizes each buy from the gap to a growing target, and never closes the position.

## Reproduce

Engine: commit `a0e400c3438e29dd0839bca6b081491c097606b2`. This folder adds no engine code. Run the commands from the repository root.

**What was tested:** everything below was run on Windows 11 with .NET SDK 10.0.405, using Windows PowerShell 5.1 for the scripts and Git Bash for the curl path. The `dotnet` commands are the same on Linux and macOS, but I did not run them there. The two PowerShell scripts are written to also work in PowerShell 7 (`pwsh`), but were not tested there either.

### Data

The data is Binance BTCUSDT spot daily candles from Binance's public market-data endpoint; no account or key is needed. The CSV is not committed, because I could not confirm that Binance's terms allow redistributing it. Both ways below must produce a file with this SHA-256:

`8d592ca65eadb40a514ab5ecc6f6bc6583d892da02edf8c425a2991b263af50e`

Three downloads with the script and one with curl all gave that same file.

**The script (Windows PowerShell 5.1; this is the path the runs used).** It downloads the candles, checks that there are exactly 1,461 with no gaps, writes the CSV and prints its SHA-256.

```powershell
New-Item -ItemType Directory -Force ./data | Out-Null
powershell -NoProfile -ExecutionPolicy Bypass -File examples/community/paulo-byt-value-averaging/data/fetch-btcusdt-1d.ps1 -OutFile ./data/btcusdt-1d-2022-2025.csv
```

**The same requests with curl (Linux, macOS, Git Bash).** The script makes exactly two requests. Binance returns at most 1,000 candles per request, so the second starts one day after the 1,000th candle opened.

```
https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d&startTime=1640995200000&endTime=1767225599999&limit=1000
https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d&startTime=1727395200000&endTime=1767225599999&limit=1000
```

- `1640995200000` is 2022-01-01 00:00 UTC, when the first candle opens.
- `1727395200000` is 2024-09-27 00:00 UTC, when candle 1,001 opens.
- `1767225599999` is 2025-12-31 23:59:59.999 UTC, when the last candle closes.
- The first request returns 1,000 candles and the second 461.

Each candle comes back as an array. A CSV row is `closeTime + 1, open, high, low, close, volume`: the time Bytex's own Binance adapter stamps a candle at, followed by the prices and volume exactly as Binance sent them, as text. The file has a header line, LF line endings and no byte-order mark. This does the conversion with python3:

```sh
mkdir -p ./data
curl -fsS -o ./data/klines-1.json 'https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d&startTime=1640995200000&endTime=1767225599999&limit=1000'
curl -fsS -o ./data/klines-2.json 'https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d&startTime=1727395200000&endTime=1767225599999&limit=1000'
python3 - ./data/klines-1.json ./data/klines-2.json > ./data/btcusdt-1d-2022-2025.csv <<'EOF'
import json, sys
rows = [k for f in sys.argv[1:] for k in json.load(open(f))]
assert len(rows) == 1461 and rows[0][0] == 1640995200000, "wrong candle count or start"
assert all(b[0] - a[0] == 86400000 for a, b in zip(rows, rows[1:])), "gap in the data"
lines = ["timestamp,open,high,low,close,volume"] + [f"{k[6] + 1},{k[1]},{k[2]},{k[3]},{k[4]},{k[5]}" for k in rows]
sys.stdout.buffer.write(("\n".join(lines) + "\n").encode())
EOF
sha256sum ./data/btcusdt-1d-2022-2025.csv   # macOS: shasum -a 256 ./data/btcusdt-1d-2022-2025.csv
```

I ran this exact block in Git Bash on Windows (curl 8.19, Python 3.13). It printed the SHA-256 above, and the file was byte-identical to the script's.

### Instrument

`data/binance-btcusdt.instrument` is the engine's own parse of Binance's BTCUSDT definition. It was made with `catalog fetch-instruments --venue BINANCE --quote USDT --base-url https://data-api.binance.vision`, then edited in two ways:

- `info.raw` (Binance's raw response) was removed.
- `eventTime` and `createdTime` were set to 0, so the file does not change with the time it was fetched.

It is not named `.json` because the repository's `ShippedExampleTests` reads every `.json` file under `examples/` as a configuration or a strategy document.

### Catalog

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./data/catalog-btcusdt-1d --file examples/community/paulo-byt-value-averaging/data/binance-btcusdt.instrument
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./data/catalog-btcusdt-1d --file ./data/btcusdt-1d-2022-2025.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./data/catalog-btcusdt-1d
```

The import reports `Imported 1461 bars` and the check reports `Nothing to report.`

### Validate and run

Each document validates with only the `NO_EXIT` warning. The benchmark also reports `DISCONNECTED_NODE` (INFO) for its unused `bars` node. Each backtest writes to `./data/reports/<runId>/`.

**The strategy (the run to reproduce)**

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/paulo-byt-value-averaging/strategy.json --catalog ./data/catalog-btcusdt-1d
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/paulo-byt-value-averaging/backtest.json
```

**Optional: the DCA benchmark**

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/paulo-byt-value-averaging/benchmark/strategy.json --catalog ./data/catalog-btcusdt-1d
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/paulo-byt-value-averaging/benchmark/backtest.json
```

### The figures above

`summarize.ps1` recomputes the figures in the results tables from a run's reports and the CSV, and checks every buy day against the rule. The whole account is its "Cash left" plus its "Final holdings value". On Linux or macOS, use `pwsh -File` instead of `powershell -NoProfile -ExecutionPolicy Bypass -File` (not tested).

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File examples/community/paulo-byt-value-averaging/summarize.ps1 -ReportDir ./data/reports/paulo-byt-value-averaging -Csv ./data/btcusdt-1d-2022-2025.csv
powershell -NoProfile -ExecutionPolicy Bypass -File examples/community/paulo-byt-value-averaging/summarize.ps1 -ReportDir ./data/reports/paulo-byt-value-averaging-benchmark-dca -Csv ./data/btcusdt-1d-2022-2025.csv -Dca
```

## AI used

AI used: Claude Code helped build and run this; I reviewed it.
