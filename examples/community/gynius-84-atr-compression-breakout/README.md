# ATR compression breakout (long-only)

**Entry for the Bytex hackathon Track 2, Community strategy.** Original strategy, JSON strategy document (schema 2.0), Apache-2.0 like the rest of the repository.

## Trading idea

A tight range is not the trade; the expansion out of it is. This strategy waits for a
volatility contraction (a Donchian channel that is narrow relative to ATR), requires a
trend gate to be open, and buys the first close above the channel. It is long-only:
one market entry, one protective bracket per trade, no pyramiding, no averaging down.

- **Market:** SIM `bx-market:v2/SIM/BTCUSDT` (spot, BTC/USDT), **1-minute bars**, last price.
- **Data:** 5,000 synthetic bars from the repository's own generator (seed 7, no real venue data). 2025-01-01T00:01Z to 2025-01-04T11:20Z.

### Entry conditions (all true on the same bar close)

1. **Squeeze (setup):** `(Donchian(24, excludeCurrent) upper − lower) / ATR(14) < 3.2`.
   The 24-bar channel is narrow compared with how far bars currently travel: the range is coiled.
2. **Breakout (trigger):** the bar **close crosses above** the Donchian(24, excludeCurrent) upper, judged at `barClose` only. `excludeCurrent` is true, so the current bar can break a channel built only from completed bars.
3. **Regime gate (all three):**
   - `ADX(14) > 20` — some directional energy is present, a dead market is skipped;
   - `+DI(14) > −DI(14)` — the directional pressure is on the buy side;
   - `EMA(60)` slope over 10 bars > 0% — the higher-level flow is rising.

### Exit conditions

`risk.exit` brackets every entry fill the moment it happens:

- **Stop:** 2.5 × ATR(14) below the fill price (ATR taken from the entry bar).
- **Target:** 3R, i.e. three times the distance between the fill and that stop.
- **Trail:** after the trade is 1R in profit the stop moves to breakeven; it never loosens.
- **Time stop:** none.

A closed position returns the strategy to the entry phase and it waits for the next squeeze
breakout. Order flow: entry = market buy; exits = reduce-only stop-market and limit orders
owned by the `risk.exit` node.

### Position sizing and risk rules

- **Fixed size:** 0.25 BTC per trade (parameter `size`). No compounding of size, no adds.
- **One side, one position:** long-only; `onlyWhenFlat = true`; no short entries; no pyramiding or safety orders.
- **Per-trade risk:** 0.25 BTC × 2.5 ATR. The stop-outs in the reported run cost between 25 and 78 USDT each (0.03–0.08% of the 100,000 USDT starting balance). The wide stop is deliberate: the entry is a breakout, and a stop inside the noise gets taken out before the move develops.
- **Reward/risk:** 3:1 at the target; the breakeven trail removes the loss on trades that reach +1R first.
- **Account:** 100,000 USDT and 10 BTC starting cash balances; 0.1% maker and 0.1% taker fee from the SIM instrument definition. The BTC balance is untouched by design.

## Result of the committed run

Real output of the engine, stored in `result.json` (currency **USDT**, quantity **BTC**):

| Figure | Value |
| --- | ---: |
| Fills | 28 (14 buys, 14 sells) |
| Orders | 36 |
| Positions opened / closed | 12 / 12 (all long) |
| Exit reasons | 8 stop, 4 target |
| Winners / losers | 4 / 8 (win rate 33.33%) |
| Average winner / loser | +123.21 / −57.25 USDT |
| Commissions | 319.81755733 USDT |
| Realised P&L | +34.87011142 USDT |
| **Final account value (USDT)** | **100,034.87011142 USDT** (start 100,000) |
| Return | +0.03487% |
| **Maximum drawdown** | **220.37715826 USDT (0.2203%)** |
| Profit factor / Sharpe | 1.076 / 1.445 |

Gross profit before fees is +354.69 USDT; commissions take 319.82 USDT of it. On a
synthetic random walk the edge is thin and mostly consumed by costs — four 3R targets pay
for eight ATR stops. The point of the entry is that the rules are explicit, the risk per
trade is bounded and small, and the run reproduces exactly. This is not a claim of profit
on real BTC.

Parameter note: the first configuration tried (1.5 ATR stop, 2R target) lost about 0.6%
in fees over 19 trades; widening the stop to 2.5 ATR and the target to 3R reduced trade
count and fees and is what is committed. No other dataset was used for selection.

## Reproduce

From the repository root, with the .NET 10 SDK (engine version 1.0.1, commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`):

```sh
# 1. Build
dotnet build

# 2. Generate the synthetic catalog (deterministic, seed 7, 5000 minute bars).
#    The catalog is generated data: the entry's .gitignore excludes catalog/, do not commit it.
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/gynius-84-atr-compression-breakout/catalog 5000

# 3. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/gynius-84-atr-compression-breakout/strategy.json --catalog examples/community/gynius-84-atr-compression-breakout/catalog

# 4. Run the backtest; the report lands in reports/gynius-84-atr-compression-breakout/
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/gynius-84-atr-compression-breakout/backtest.json --output ./reports
```

`backtest.json` uses paths relative to the repository root; it names the catalog above and
`strategy.json` as `payload.documentPath`, with no parameter overrides (the defaults in
`strategy.json` are the reported configuration). The `result.json` submitted here is
`reports/gynius-84-atr-compression-breakout/result.json` from step 4, copied unchanged
(sha256 `c3e2ddb25f6b28b226ae6e5796b7523da48d386aaa8e4c7e0d98602616ef9309`). A second run
reproduced every figure; only the wall-clock fields `runStarted`, `runFinished` and
`elapsedSeconds` differ between runs.

### Data identity

- Generator: `examples/Bytex.Examples/TestData.cs` (`RandomWalkBars`), 5000 bars, start price 50000, seed 7, start 2025-01-01T00:00Z, 1-minute step; written by `write-sample-catalog` (`examples/Bytex.Examples/Program.cs`).
- Catalog commit id (bars): `542d38ec85ef4de78b8caceed39192bb` — rows 5000, range 1735689660000000000–1735989600000000000 ns.
- `bars/.../segments/1a487965c7d3423ea13bba4ce9ba9d76.parquet` — sha256 `8d2e2f1320f93395402d33a58aa51d4eda611dfa825ec61121c12e805019f747`, 317,838 bytes.
- `instruments/bx-market:v2/SIM/BTCUSDT.json` — sha256 `1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a`.

### Files

- `strategy.json` — the strategy document (JSON schema 2.0).
- `backtest.json` — runnable backtest configuration.
- `result.json` — engine output of that configuration.
- `.gitignore` — keeps the generated `catalog/` out of the pull request.
