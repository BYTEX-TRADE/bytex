# Flow-tide reclaim — BTCUSDT 4h (CheynaX)

DoraHacks hackathon, **Community strategy** track. One original JSON strategy
document, no C# and no engine changes.

## Idea

A long-only trend-pullback reclaim that asks three independent questions
before it buys, so a single noisy oscillator cannot put it in a trade:

1. **Tide** — is the market in an uptrend? The 4h close must be above
   EMA(200).
2. **Momentum reclaim** — has the pullback actually turned? RSI(14) must
   cross back **above 50** on this bar. (The constant 50 is built with two
   `ind.math` nodes — `rsi * 0`, then `+ 50` — because `cond.cross` compares
   two series.)
3. **Flow** — is volume confirming? On-balance volume must be higher than it
   was 5 bars ago (`ind.slope` of `ind.obv` over 5 bars > 0).

Entry is a market buy, only when flat, sized at **25% of the free USDT
balance**. The position is protected by `risk.exit`:

- stop **2 × ATR(14)** below the fill,
- target **2R** (twice the entry-to-stop distance),
- **60-bar time stop** (10 days on 4h bars) so a trade that goes nowhere
  does not sit in the account,
- no trailing stop — the fixed bracket is the tested rule.

One position at a time: the document moves to an "In position" phase on
`buy:filled` and back to "Entry" on `protect:closed`.

## Files

| File | What it is |
|---|---|
| `strategy.json` | Version 2 strategy document (validated: `valid (0 warnings)`, also with `--catalog`). |
| `backtest.json` | Runnable Engine backtest configuration (paths relative to the repository root). |
| `result.json` | The Engine's own JSON result from that configuration. |
| `instrument-btcusdt.json` | Instrument definition for `catalog add-instrument` (0.1% maker/taker fee), for regions where `fetch-instruments` is geo-blocked. |
| `data-checksums.txt` | SHA-256 of the 47 monthly Binance Vision archive zips used. Data itself is not redistributed. |

## Data

Binance spot BTCUSDT 4h klines from the public Binance Vision archive,
2023-01-01 → 2026-11-30 UTC, **8,580 bars, no gaps** (verified: every
consecutive pair is exactly 4h apart).

Acquisition (one zip per month, `YYYY-MM` from `2023-01` to `2026-11`):

```sh
curl -fsSL -O https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-YYYY-MM.zip
sha256sum BTCUSDT-4h-*.zip   # compare with data-checksums.txt
```

Convert the zips to one CSV with columns
`timestamp,open,high,low,close,volume` (open time in unix milliseconds;
newer archive files use microseconds — divide those by 1000), then, from the
repository root:

```sh
dotnet run -c Release --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog --file examples/community/CheynaX-flow-tide-reclaim/instrument-btcusdt.json
dotnet run -c Release --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./btc4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
```

## Reproduce

Engine v1.0.1 (commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`), .NET SDK 10.0.405,
Linux x86_64. From the repository root, with the catalog prepared as above:

```sh
dotnet run -c Release --project src/Bytex.Cli -- documents validate \
  --document examples/community/CheynaX-flow-tide-reclaim/strategy.json --catalog ./catalog
# Flow-tide reclaim (BTCUSDT 4h): valid (0 warnings)

dotnet run -c Release --project src/Bytex.Cli -- backtest \
  --config examples/community/CheynaX-flow-tide-reclaim/backtest.json --output ./reports
```

Starting balance 100,000 USDT cash, 0.1% taker fee, `ohlcPath` bar execution.
The Engine writes `reports/flow-tide-reclaim/result.json`; the copy submitted
here is that file. Originally submitted on Engine commit `a0e400c`
(88 positions, +12.58%); rerun on Engine v1.0.1 on 2026-12-23 at the
organizers' request, and the figures below are the v1.0.1 output.

## Result (2023-01-01 → 2026-11-30, 8,580 bars)

```text
Orders: 279  Positions: 91 (closed 91, open 0)
Win rate: 40.7 %  Winners: 37  Losers: 54  Avg duration: 2.20:34:17
[USDT] start 100,000.00  end 109,477.48  pnl +9,477.48 (+9.48%)  fees 5,007.26
       max drawdown 9,145.35 (7.71%)  sharpe 0.44  sortino 0.71
       profit factor 1.26  expectancy 104.15 USDT
```

Figures a reviewer can check in `result.json`: `totalOrders` 279,
`totalPositions` 91, USDT `endingBalance` 109477.48, `totalCommissions`
5007.26, `maxDrawdownPercent` 7.71, `profitFactor` 1.26. All amounts are
USDT; position sizing is 25% of balance per trade, so returns scale with
that choice and are not a promise about live trading.

## Robustness, honestly

The parameters are round numbers (EMA 200, RSI 14 crossing 50, OBV slope 5,
2 ATR stop, 2R target), not fitted decimals. In an independent Python
reimplementation of the same rules over the same bars, the neighbourhood
was mostly positive but not uniformly: OBV lookbacks 3/5/7/10 and RSI
crossings 48/50 stayed profitable, while an RSI crossing at 52 turned the
result negative, and a 1.5 ATR stop also lost money. The strategy therefore
depends on giving the trade room (2 ATR) and on entering at the momentum
midline rather than chasing strength above it. It is long-only and will sit
out — or bleed slowly through failed reclaims — in a long downtrend below
EMA(200); the 7.71% max drawdown above happened inside a mostly rising
2023–2026 sample.

## AI disclosure

AI tools were used to write the document and this README. Validation and
both backtest runs were executed for real on the Engine commit above, and
the figures are the Engine's output, not the AI's.
