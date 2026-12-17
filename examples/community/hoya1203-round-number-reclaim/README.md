# Round-number sweep and reclaim — BTC/USDT 4h

A 4-hour bar that pokes **below a round number and closes back above it** has done two
things at once: it reached the prices where resting stops sit under the level, and it
failed to hold there. This entry buys that failure in an uptrend, puts the stop under the
wick that did the reaching, and lets the winner run behind an ATR trail.

- Market: **OKX BTC-USDT spot** (cash account, no leverage, long only — spot cannot short)
- Timeframe: OKX **4H** provider candles, evaluated at bar close
- Window: **2023-01-01 → 2026-12-17**, 8,677 bars
- Engine: `bytex` at the commit this branch is based on, `Bytex.Examples`/CLI version 0.11.0

## The idea

Round numbers on bitcoin ($30k, $60k, $100k, and every $5k in between) are where orders
cluster: stops sit just below them, because that is where a trader decides a level "held".
A wick through one of those levels is the market taking that liquidity. What follows is
the part worth trading — if the bar cannot *close* below the level, the break was liquidity
taking rather than a change in trend, and the price tends to return to where it came from.

Two filters keep the entry from becoming "buy every lower wick":

1. **Trend.** The close must be above the EMA of 100 bars (~16 days on 4h). Sweeping a
   round number works as a dip-buy inside an uptrend; in a downtrend the sweep is the trend
   and buying it is catching a falling knife. The 2023–2026 window is mostly one long
   uptrend with two corrections, and the sweep table below shows how much of the result
   depends on this filter being short rather than long.
2. **The wick has to actually go through the level.** The low must be at least **0.1 %**
   below the round number beneath the close. A graze is a touch; a 0.1 % pierce on a
   $60,000 instrument is $60 of stop-running, which is the smallest move that says somebody
   was taken out rather than merely tested.

The bar shape is then required to show the reclaim: a **bullish pin bar** — lower wick at
least 60 % of the bar's range, body at most 35 % of it. The close therefore sits in the top
part of a bar that traded under the round number, which is the pattern the whole entry is
about.

## Rules

| | |
| --- | --- |
| Setup | close crosses nothing and chases nothing: on a closed 4h bar, `low < round(close, 5000)`, `(low − round(close, 5000)) / round ≤ −0.1 %`, bullish pin bar (wick ≥ 0.60 of range, body ≤ 0.35), and `close > EMA(100)` |
| Entry | market buy on the next bar (the document evaluates on bar close; `onlyWhenFlat` = true, so one position at a time) |
| Stop | the setup bar's low, minus 0.2 × ATR(14) |
| Target | none active — 10R is a backstop; the trail is what exits |
| Trail | once the trade is 1R in profit, the stop follows 3 × ATR(14) behind the close and never loosens |
| Sizing | risk 1 % of the balance per trade (`riskPercent`), capped at 25 % of the balance in one position |
| Fees | taken from the instrument: OKX spot 0.10 % taker, 0.10 % maker (`catalog fetch-instruments`) |
| Fills | the engine's simulated venue: fills bounded by the size on offer, market orders at the touch |

## Result

`result.json` in this directory is the report the configuration below produced.

| Figure | Value |
| --- | --- |
| Trades | 78 orders, **26 closed positions**, 0 open at the end |
| Winners / losers | 10 / 16 (**38.5 %** win rate) |
| Net P&L | **+6,827.16 USDT (+6.83 %)** on 100,000 USDT |
| Fees paid | 1,331.92 USDT (19.5 % of the gross gain) |
| Max drawdown | 3,876.01 USDT (**3.54 %**) |
| Profit factor | **2.09** |
| Sharpe / Sortino | 0.48 / 0.83 |
| Average trade | 262.58 USDT, average hold ~3 days 6 h |

Read it for what it is: **a small, low-frequency edge, not a money printer.** 26 trades
over four years is a thin sample, the fees take a fifth of the gross, and a 38.5 % win rate
with a 2.09 profit factor means the result rests on a handful of large winners. It is
published because it is reproducible and explainable, and because a 4h bar-close document
that anyone can run twice and compare is a better contribution than a curve fit.

## Reproduce it

From the repository root, with the .NET 10 SDK:

```sh
# 1. the bars this run used (OKX public REST, no key). 8,677 bars, SHA-256 d72ba865a00c5be545a9f873000ad408d00a5001ed182d7a402adbd66e00494b
python3 examples/community/hoya1203-round-number-reclaim/fetch.py okx-btcusdt-4h.csv --until 1797465600000

# 2. a catalog at ./catalog with the instrument definition and those bars
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments -p ./catalog --venue OKX --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog \
    -f ./okx-btcusdt-4h.csv -k bars -i "bx-market:v2/OKX/BTC-USDT" \
    --candle-series "bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider" \
    --timestamp-format unix_ms \
    --columns timestamp=timestamp,open=open,high=high,low=low,close=close,volume=volume

# 3. the document validates with nothing to report
dotnet run --project src/Bytex.Cli -- documents validate \
    --document examples/community/hoya1203-round-number-reclaim/strategy.json

# 4. the run (writes reports/community-round-number-reclaim/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
    --config examples/community/hoya1203-round-number-reclaim/backtest.json \
    --output ./reports
```

`backtest.json` reads `./catalog`, which step 2 creates at the repository root; remove the
catalog afterwards if you do not want it in your checkout. Running step 4 twice produces
the same result: the run is single-threaded and deterministic, and the only fields that
differ between two runs of `result.json` are `runStarted`, `runFinished` and
`elapsedSeconds`.

## Data

- Source: OKX public REST `GET /api/v5/market/history-candles`, `instId=BTC-USDT`,
  `bar=4H`, paginated backwards 100 bars at a time.
- `fetch.py` in this directory is the exact script, kept next to the result so the claim
  "this is what it ran on" can be checked instead of trusted. It keeps only candles OKX
  has closed (`confirm = 1`), which is what makes the file stable between runs.
- 8,677 bars, 2023-01-01T00:00:00Z → 2026-12-17T00:00:00Z,
  SHA-256 `d72ba865a00c5be545a9f873000ad408d00a5001ed182d7a402adbd66e00494b`.
- The instrument definition comes from the venue itself (`catalog fetch-instruments`), so
  tick size, step size and fees are OKX's rather than this README's.
- OKX's terms permit use of its public market data; the bar file is not committed here,
  only the script that fetches it.

## Parameter sweep (what else was tried)

Every row is the same document with one parameter overridden, run over the same 8,677
bars. The row in bold is what this entry ships. The sweep is here so the choice is
visible rather than implied — and because it is the honest answer to "did you tune this?":
yes, the two parameters below were chosen after looking at the sweep, and the spread
between neighbouring values is wide enough that the result should be read as "there is
something here", not as a calibrated expectation.

| Override | Trades | Win rate | Net | Max DD | Profit factor |
| --- | --- | --- | --- | --- | --- |
| **`emaPeriod` 100, `piercePct` 0.1** (shipped) | 26 | 38.5 % | **+6.83 %** | 3.54 % | 2.09 |
| `piercePct` 0.5 | 15 | 46.7 % | +5.01 % | 3.36 % | 2.24 |
| `piercePct` 0.25 | 20 | 40.0 % | +4.61 % | 3.74 % | 1.86 |
| `piercePct` 0 (no pierce filter) | 28 | 35.7 % | +6.22 % | 3.69 % | 1.91 |
| `emaPeriod` 200, `piercePct` 0.1 | 31 | 25.8 % | +1.39 % | 4.68 % | 1.18 |
| `emaPeriod` 300, `piercePct` 0.1 | 32 | 21.9 % | +0.05 % | 5.34 % | 1.01 |
| `step` 2,500 (round numbers every $2.5k) | 50 | 28.0 % | +2.20 % | 5.08 % | 1.13 |
| `step` 10,000 (every $10k) | 16 | 31.3 % | +0.23 % | 3.13 % | 1.04 |

What the sweep says, plainly:

- The **trend filter is the load-bearing part**: 100 bars is +6.83 %, 200 is +1.39 %, 300 is
  +0.05 %, and the win rate falls with the window (38.5 % → 25.8 % → 21.9 %) while the
  drawdown grows. The entry is a dip-buy and it needs an uptrend that is still recent
  rather than a long-run average. That also means the choice of 100 is the choice that
  makes the result, and a shorter window than that would be fitting the 2023–2024 advance.
- The **pierce depth is close to flat** across 0 → 0.5 % (+6.83 %, +4.61 %, +5.01 %): it
  changes how often the entry fires (28 → 15 trades) far more than it changes the outcome.
  Removing it entirely is not much worse, which is worth knowing before believing it is the
  clever part of the idea — the pin bar and the trend filter are doing the work.
- **Denser round numbers are worse**: every $2.5k nearly doubles the trade count (26 → 50),
  doubles the fees (1,332 → 2,536 USDT) and halves the return, and every $10k is too sparse
  to matter. That is the fee arithmetic of a strategy that pays 0.1 % twice a trade.

## What would make me not trade this

- Four years and 26 trades is a small sample; one bad regime is enough to move the number
  a long way.
- Long-only spot means the strategy sits out every downtrend instead of shorting them,
  which is also why the 2025 drawdown costs it nothing but time.
- The stop is placed from the setup bar's wick, so a bar with an unusually long wick sizes
  the position small (risk is fixed at 1 %, so the size shrinks). That is intended, but it
  means the best-looking setups take the smallest positions.
- A 4h bar close is the only decision point: nothing here reacts inside a bar, and a sweep
  that happens and reverses within the same 4 hours is invisible.
