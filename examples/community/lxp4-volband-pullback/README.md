# lxp4-volband-pullback

A long-only spot strategy on hourly candles: a volatility-band-gated Donchian breakout arms a signal, the **first pullback that touches the breakout level within 5 candles** enters at the next candle's open, and an ATR trailing stop or a time stop exits.

Submitted under `examples/community/lxp4-volband-pullback/` per the community strategy rules. Engine: **1.0.1**, commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

## Idea

Trend breakouts fail in two regimes: dead, low-volatility chop (false breaks) and blow-off tops (late entries). This strategy trades the middle band, and it refuses to chase: a breakout alone is not an entry. Entry needs a second event — a pullback — inside a bounded window.

**The original core is the timed three-step entry state machine, not any single indicator.** Every component (Donchian channel, ATR, chandelier exit) is a standard public-domain building block; the strategy's identity is the sequence and its cancellation rule:

```
Idle ──(candle closes above Donchian upper, gate in band)──▶ Armed(breakoutLevel)
Armed ──(first candle with low ≤ breakoutLevel, gate in band, close ≥ floor)──▶ PendingEntry ──(next open fill)──▶ InPosition
Armed ──(5 candles with no touch)──▶ Idle            (timeout cancel)
Armed ──(candle closes below breakoutLevel − 1×ATR)──▶ Idle   (invalidation cancel)
```

Compared with the repository's example `EmaCross` (a stateless moving-average crossover that enters and exits on the same condition it observes), this strategy keeps per-instrument state across candles, separates the signal candle (breakout) from the entry candle (later pullback touch), enters only if the touch happens inside the window, and cancels the armed signal if it does not. One breakout produces at most one entry, and only on the first qualifying pullback.

Rule definitions (implemented exactly as written in `plugin/VolbandPullbackStrategy.cs`):

1. **Regime gate — checked on both candles.** `ATR(14)/close` must lie in `[0.004, 0.025]` (0.4 % – 2.5 %) on the **breakout candle** (otherwise no signal is armed) **and** on the **pullback-touch candle** (otherwise the armed setup is discarded). Rationale: "trade only while the regime is in the band" means a breakout that happened in an excluded regime (e.g. dead chop) is not a valid signal to start with, and the entry moment itself must also be in-band. The gate is not re-checked while a position is open; exits do not depend on it.
2. **Breakout / arming.** At the close of a completed candle, `close > DonchianUpper(20, excludeCurrent)`, where the band is the highest high of the **20 candles before** the breakout candle. The breakout level is that Donchian upper value. `Armed` records it and starts a 5-candle window.
3. **Pullback touch.** Each following candle (bars 1..5 of the window) is evaluated once it has closed. A touch is: **intra-bar `low ≤ breakoutLevel`** (not a close-based reclaim test), on a candle that **closes at or above the invalidation floor** `breakoutLevel − 1.0 × ATR(14)`. All inputs are from the completed candle, so there is no lookahead; the entry order is placed after that close and fills at the **next candle's open**. If the touch candle is outside the regime gate, the setup is discarded. The ATR-based floor is the "do not catch a breakdown" condition: a candle that closes under it cancels the armed signal instead of entering.
4. **Cancellation.** The armed signal returns to `Idle` when (a) 5 following candles pass without a touch (timeout), or (b) any candle in the window closes below the invalidation floor (invalidation). While a signal is armed, newer breakouts are ignored; if a signal times out and that same candle closes above the Donchian upper, it arms a new signal.
5. **Exits (evaluated on candle closes, filled at the next open).**
   - *Chandelier trailing stop*: `stop = highestCloseSinceEntry − 3.0 × ATR(14)`; exit at the next open if a candle closes at or below the stop. `highestCloseSinceEntry` is seeded with the entry fill price and updated with each completed candle's close.
   - *Time stop*: at the close of the candle where bars held reaches 24 (the entry-fill candle counts as bar 1), exit at the next open if `highestCloseSinceEntry − entryPrice < 1.0 × ATR(14)` (ATR measured on the touch candle that triggered the entry). Trailing is evaluated first; if either condition holds the reason recorded is `trail` or `time`.
6. **Sizing.** `equity` = USDT balance + base-currency holdings valued at the latest close of each instrument. `riskAmount = equity × 1 % × riskMultiplier`; `stopDistance = 3.0 × ATR(14)` of the touch candle; `qty = min(riskAmount / stopDistance, 50 % × equity / close, affordable quote)`, rounded down to the instrument's size increment (`0.000001`). The affordable quote cap is `freeQuote × 0.999 / (collarPrice × (1 + feeRate))` so the resting next-open order can never be denied for insufficient funds.
7. **Kill switch.** After **3 consecutive losing trades** (trade PnL = sell proceeds net of fees − buy cost including fees), risk per trade is halved (`× 0.5`) for the next **4** entries, then returns to normal. The losing streak resets when the cooldown starts and on any non-losing trade.
8. **Cost filter.** No entry if estimated round-trip fee + slippage exceeds **30 bps** of notional. With the documented assumptions the estimate is `2 × (10 + 2) = 24 bps`, which passes; raising the fee or slippage assumptions above the cap blocks all entries.

## Market

- Instruments: **BTC/USDT and ETH/USDT spot** (OKX spot pairs), simulated on the engine's `SIM` venue with a cash account. Long-only, spot, no leverage, no shorting, no funding assumptions, no live exchange and no credentials.
- Data: public OKX v5 market data `GET /api/v5/market/history-candles` (`instId=BTC-USDT` / `ETH-USDT`, `bar=1H`, `limit=100`, paged with `after`, no API key, no subscription).
- Window: **2025-12-01 00:00 UTC → 2026-12-01 00:00 UTC** (open time) = **8,760 hourly candles per instrument**; the engine runs `2025-12-01T01:00Z → 2026-12-01T00:00Z` because bars are stamped with their close time (OKX open time + 1 hour, the same convention as the engine's OKX history adapter). Only venue-confirmed candles (`confirm == "1"`) are used and the fetch script fails on any missing hour.
- Acquisition: `python3 examples/community/lxp4-volband-pullback/fetch_data.py --out ./data` (stdlib Python only).
- Dataset checksum (SHA-256, also in `checksums.txt`):
  - `data/BTCUSDT-1h.csv` — `cb1443ac7a2d5ee196e9c95c0958857edae392e17b271c41a200ac907ff359ce`
  - `data/ETHUSDT-1h.csv` — `4f23fa9b271067867bc82f5ebb868ea9511b2cce4ab53b65d2d84b08b39d6937`
- Raw CSVs are not committed here; public exchange candles are fetched and the script verifies the checksums above. Instrument definitions (`instruments/sim-btcusdt.json`, `instruments/sim-ethusdt.json`) are shipped and also checksummed.
- Related work (checked 2026-12-26, read-only): in this repository snapshot `examples/community/` contains only its `README.md` (no merged community strategies). A public GitHub issue/PR search returned 0 results for `volband`, 129 for `pullback`, 92 for `donchian` and 16 for `chandelier`; the closest titles are #4108 "Volatility Regime Pullback", #3772 "Donchian Volatility Breakout" and #2566 "regime breakout chandelier". No other entry's code was read or copied. DoraHacks build titles are not publicly listed, so this is not a claim that no similar idea exists elsewhere.

## Timeframe

- Candles: **1h**, stamped at close time (bar covers the preceding hour).
- Backtest window: 2025-12-01 00:00 UTC → 2026-12-01 00:00 UTC (8,760 bars per instrument).
- Starting balance: **100,000 USDT** (cash, spot; no coin balances).
- Fees: **10 bps per side** (`fees.mode = custom`, `maker = taker = 0.001`; the instrument files store the same 10 bps so the venue default agrees).
- Fill assumption: every signal is evaluated on a **completed** candle; the order is placed with `TimeInForce.AtTheOpen` and fills at the **next candle's opening price** (taker), not at the decision candle's close. Because the engine's auction order must be a limit order, the order carries a non-binding collar `±5 %` through the decision close (`auctionCollarPct = 0.05`: buy limit above, sell limit below); the fill price is the opening auction price, not the collar, and a gap larger than 5 % in one hour would expire the order (0 occurrences in this run). There are no intrabar stop orders: trailing and time stops act on candle closes and fill at the next open. Any position still open at the end of the window is closed by the engine's terminal paper close at the last cached price (none remained open: 150 closed, 0 open).
- No seed is needed: the simulated venue has `probSlippage = 0` and the run is deterministic (see Reproduce).

## Entry and exit conditions

- **Arm** when, on a completed candle: regime gate active (`0.004 ≤ ATR(14)/close ≤ 0.025`), `close > DonchianUpper(20, excludeCurrent)`, no position and phase `Idle`.
- **Enter long** when, on one of the next ≤ 5 completed candles: regime gate active, `low ≤ breakoutLevel`, and `close ≥ breakoutLevel − 1.0 × ATR(14)`, with phase `Armed`, no open position in the instrument and fewer than 2 concurrent positions; the market-on-open order fills at the next candle's open.
- **Cancel** the armed signal when a window candle closes `< breakoutLevel − 1.0 × ATR(14)`, or after 5 candles without a touch, or when the touch candle is outside the regime gate.
- **Exit** at the next candle's open on either: candle close `≤ highestCloseSinceEntry − 3.0 × ATR(14)` (trailing); or at bar-held 24, `highestCloseSinceEntry − entryPrice < 1.0 × ATR(14 at entry touch candle)` (time stop); or the backtest window end.
- One entry per instrument at a time; re-entry requires a fresh breakout signal.

## Position sizing and risk rules

- Risk per trade: **1 %** of current equity ÷ stop distance (`3.0 × ATR(14)` at the touch candle), halved to 0.5 % during a cooldown.
- Per-position cap: **50 %** of equity (notional), also bounded by free USDT. Max concurrent positions: **2** (one per instrument).
- Kill switch: after **3** consecutive losing trades, risk per trade is **halved for the next 4** trades.
- Cost filter: no entry if estimated round-trip fee + slippage exceeds **30 bps** of notional (estimate under the documented assumptions: 24 bps).

## Reproduce the run

From the repository root, with the staged files at `examples/community/lxp4-volband-pullback/` (commands run and verified on 2026-12-26, Linux, .NET SDK 10.0.405):

```sh
# 1. fetch the public OKX hourly candles into ./data and verify their SHA-256 checksums
python3 examples/community/lxp4-volband-pullback/fetch_data.py --out ./data

# 2. build the local catalog: instrument definitions, then hourly bars
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/lxp4-volband-pullback/instruments/sim-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/lxp4-volband-pullback/instruments/sim-ethusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./data/BTCUSDT-1h.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./data/ETHUSDT-1h.csv --kind bars --instrument bx-market:v2/SIM/ETHUSDT --candle-series bx-candle:v2/SIM/ETHUSDT/hour/1/last/provider --timestamp-format unix_ms

# 3. build the C# plugin into ./plugins/volband-pullback (0 warnings, 0 errors)
dotnet build examples/community/lxp4-volband-pullback/plugin/VolbandPullback.csproj -c Release -o ./plugins/volband-pullback

# 4. run the backtest; the Engine writes reports/lxp4-volband-pullback/result.json
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/lxp4-volband-pullback/backtest.json --output ./reports
```

The build command also works from any clone path because `plugin/VolbandPullback.csproj` references the engine projects by relative path (`../../../../src/...`). The entry is a C# plugin, so the `documents validate` step for JSON entries does not apply; the equivalent checks are the clean plugin build and the engine backtest exiting 0 without faulted strategies. Note: if your environment cannot start the Roslyn compiler server (MSBuild error `MSB3883: Unexpected exception`), append `-p:UseSharedCompilation=false` to the `dotnet build` / `dotnet run` commands; it changes only the build, never the backtest result (this is how the clean-room rerun below was checked in a restricted sandbox).

**Figures a reviewer can check in `result.json`** (`reports/lxp4-volband-pullback/result.json`, currency USDT, quantities in base units):

| Field | Value |
| --- | --- |
| `totalOrders` / fills (`fills` length) | 300 orders / 300 fills |
| `totalPositions` (closed / open) | 150 / 150 / 0 |
| `currencies[0].endingBalance` (USDT) | **86,751.13918449 USDT** (start 100,000) |
| `currencies[0].totalPnl` | −13,248.86081551 USDT (−13.25 %) |
| `currencies[0].totalCommissions` | 9,513.03952769 USDT |
| `currencies[0].maxDrawdown` | **19,347.30671061 USDT (18.64 %)** |
| `trades` | 48 winners / 102 losers, win rate 0.32, average winner 807.34 USDT, average loser −509.81 USDT |
| `currencies[0].sharpeRatio` / `profitFactor` / `expectancy` | −0.658 / 0.745 / −88.33 USDT |
| `backtestStart` → `backtestEnd` | 2025-12-01T01:00:00Z → 2026-12-01T00:00:00Z |

This is the honest result of the fixed parameter set on the window, not a tuned equity curve: the strategy lost money over this year (gross trading PnL before 9,513.04 USDT of fees was −3,735.82 USDT; as an observation only — not a tuned config — fees alone were ~2.55× the magnitude of the gross loss). From the submitted run's log: 226 signals armed, 150 entries filled, 67 timeout cancels, 8 invalidation cancels, 1 touch discarded by the regime gate, 22 kill-switch activations; exits were 124 trailing stops and 26 time stops.

**Determinism:** a second clean-room run (a fresh copy of the repository, data re-downloaded by `fetch_data.py`, catalog rebuilt by the four `catalog` commands above, plugin rebuilt, then the same `backtest` command) reproduced `result.json` identically after excluding the runtime metadata fields `runId`, `runStarted`, `runFinished`, `elapsedSeconds` (1,351 events, 300 orders, 300 fills, 150 positions, same account/equity curves), and `fills.csv`, `orders.csv`, `positions.csv` and `equity_USDT.csv` were byte-identical.

## Files

| File | Contents |
| --- | --- |
| `plugin/VolbandPullbackStrategy.cs` | C# strategy: the armed → pullback-touch → cancel state machine, sizing, kill switch, cost filter, next-open auction orders |
| `plugin/VolbandPullback.csproj` | Plugin project (builds into `./plugins/volband-pullback`) |
| `backtest.json` | Backtest configuration: SIM cash venue, 100,000 USDT, 10 bps fees, ohlcPath, 1h catalog setup, strategy payload with all parameters |
| `result.json` | Engine result JSON from the submitted run (verbatim) |
| `fetch_data.py` | Stdlib-only OKX klines downloader, normaliser and SHA-256 checker |
| `checksums.txt` | SHA-256 of the two data CSVs and the two instrument files |
| `instruments/sim-btcusdt.json`, `instruments/sim-ethusdt.json` | SIM spot instrument definitions (`bx-market:v2/SIM/BTCUSDT`, `bx-market:v2/SIM/ETHUSDT`) |
| `README.md` | This file |

## AI disclosure

**Did you use AI during this run? Yes — built and tested with an AI assistant.** The strategy design parameters, C# plugin, data script, backtest and README were drafted and executed with an AI coding assistant under the account owner's direction; the figures above are taken from the actual engine `result.json` produced by the commands in this README, not estimated.
