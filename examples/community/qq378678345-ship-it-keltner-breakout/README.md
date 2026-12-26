# Keltner breakout with EMA regime filter

A long-only momentum-breakout strategy. The hypothesis is that a close above
the Keltner channel upper band — an EMA envelope widened by average true range
— marks the start of a directional move, but only when the larger trend is up
(price above its 200-bar EMA). A breakout in a downtrend is ignored. Once in,
the trade is managed by a fixed ATR stop, a fixed multiple of the initial risk
and a time stop.

## Market and input

- **Instrument:** `SIM/BTCUSDT` synthetic market in the Engine's built-in
  simulator (one netting cash account).
- **Candle timeframe:** 1-minute bars (`minute/1`), 5,000 bars covering
  2025-01-01T00:00Z (first bar open) to 2025-01-04T11:20Z.
- **Inputs used:** candle close, high and low from the bar series only (no
  order book, no funding, no liquidation modelling beyond the Engine defaults).
- **Starting balances:** 1,000,000 USDT and 10 BTC.

## Trading idea and rules

Indicators (all on 1-minute closes):

| Indicator | Setting | Role |
| --- | --- | --- |
| Keltner Channel | EMA 20, 1.5 x ATR(10) | Entry reference (upper band) |
| EMA | 200 bars | Regime filter: only long above the EMA |
| ATR | 14 bars | Stop distance and position sizing |

**Entry (both conditions must be true on the same bar close):**

1. The close crosses **above** the Keltner upper band (bar-close confirmed).
2. The close is above the 200-bar EMA.

When the gate fires and the account is flat, a market **buy** order is placed
once per signal (`onlyWhenFlat: true`).

**Exit and risk:**

- **Stop:** 3.0 x ATR(14) below the entry price.
- **Target:** 3.0 R, i.e. three times the initial stop distance above entry.
- **Time stop:** 240 bars after entry (about four hours on 1-minute bars).
- **Trailing:** off for this submission (`trail.enabled: false`).
- **Sizing:** risk 1 % of the account balance per trade (`riskPercent: 1`),
  with the notional capped at 10 % of the balance (`maxPercentOfBalance: 10`).
  Position size is therefore `balance * 1% / (3.0 * ATR)`.

Every parameter is exposed as a document parameter in `strategy.json`, so a
reviewer can override it without editing nodes.

## Files

| File | Purpose |
| --- | --- |
| `strategy.json` | Engine v2 strategy document (`keltner-regime-breakout`) |
| `backtest.json` | Backtest configuration for the Engine (`bytex.document` strategy over the SIM venue) |
| `result.json` | The Engine's JSON result from that configuration (this directory's run) |
| `README.md` | This file: idea, rules, reproduction commands, results and caveats |

## How to reproduce

Use the .NET SDK required by `global.json` (10.0.405 was used on Windows 11) and
run everything from the repository root.

1. Generate the synthetic data catalog (this is what `backtest.json` points at):

   ```sh
   dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
   ```

   This writes 5,000 one-minute bars for `SIM/BTCUSDT` from the example
   generator's seeded random walk: starting price 50,000 USDT, seed 7, first
   bar at 2025-01-01T00:00Z. The data is fully synthetic and reproducible; no
   market data needs to be downloaded or licensed.

2. Validate the strategy document:

   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/qq378678345-ship-it-keltner-breakout/strategy.json
   ```

   Adding `--catalog ./catalog` also checks the document against instruments
   and coverage. Expected: `valid (0 warnings)`.

3. Run the backtest:

   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/qq378678345-ship-it-keltner-breakout/backtest.json --output ./reports
   ```

   The Engine writes `reports/community-keltner-breakout/result.json`, the CSV
   exports (`orders.csv`, `fills.csv`, `positions.csv`, `equity_USDT.csv`) and
   `tearsheet.html`. The `result.json` submitted here is the output of this
   run.

Engine version: upstream `BYTEX-TRADE/bytex` commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8` ("Document hackathon claims,
eligibility and track awards"). Results are deterministic for the same
commit, catalog and configuration.

## Results

Run id `community-keltner-breakout`, strategy `KeltnerBreakout-001`, 5,000
bars evaluated in about 0.8 s. Currency is USDT.

| Figure | Value |
| --- | --- |
| Iterations (bars processed) | 5,000 |
| Orders | 71 |
| Fills | 170 |
| Positions | 22 (21 closed, 1 still open at the end of the sample) |
| Win rate (closed) | 47.6 % (10 winners, 11 losers) |
| USDT balance (cash leg) | 1,000,000.00 → 903,265.98473025 |
| BTC balance | 10 → 11.745564 |
| Net PnL (equity change, USDT) | +3,678.00027829 (+0.37 %) |
| Realized / unrealized PnL | +3,664.05801223 / +13.94226606 |
| Commissions paid | 4,317.87209706 USDT |
| Maximum drawdown | 2,404.11038961 USDT (0.24 %) |
| Sharpe / Sortino | 4.92 / 16.53 |
| Profit factor | 1.60 |
| Expectancy per closed position | +179.26 USDT |
| Average winner / loser | +1,003.24 / -569.81 USDT |
| Largest winner / loser | +1,270.78 / -715.14 USDT |
| Average trade duration | 7,274 s (about 2 h 01 m) |

Note on the two balance rows: the strategy buys BTC with the USDT cash leg, so
at the end of the run most of the equity sits in the 11.745564 BTC position
(one trade is still open). That is why the USDT cash balance is lower while the
reported net PnL — which marks the BTC leg — is positive.

Quick places to check in `result.json`: `trades.closedPositions` = 21,
`trades.winRate` = 0.4761..., `trades.averageWinner` = 1003.239852172,
`trades.averageLoser` = -569.8129487463636, `totalOrders` = 71. Per-trade
detail is in `reports/community-keltner-breakout/positions.csv`, and the 170
fill rows are in `fills.csv`.

How to read the result honestly: 21 closed trades over 3.5 days of one
synthetic instrument is a tiny sample. The strategy paid 4,317.87 USDT of
commissions and finished +3,678.00 USDT net; the win rate is below one half
but average winners (+1,003) are much larger than average losers (-570), which
is what a 3 R target with a 3 ATR stop is designed to produce. It is an
engineering demonstration on generated data, not evidence of a live edge.

## Limitations and notes for reviewers

- **Synthetic data only.** The 5,000-bar catalog is the example project's
  seeded random walk, not BTCUSDT market data.
- **In-sample parameter choice.** The shipped numbers were picked after a
  27-combination grid on this same catalog (Keltner width 1.5 / 2.0 / 2.5,
  target 1.5 R / 2 R / 3 R, stop 2.0 / 2.5 / 3.0 ATR; all other parameters
  fixed). 16 of the 27 combinations finished positive, with net results from
  -5,336.56 to +3,678.00 USDT, 4 to 46 closed trades and win rates from 36.4 %
  to 80.0 %. The submitted combination (width 1.5, 3.0 ATR stop, 3 R target)
  was the best of that grid. No out-of-sample or walk-forward test was done,
  so the result should be read as an in-sample demonstration.
- **Trailing stop off.** A side check with the same entry and stop but
  `trail.enabled: true` (`to: breakeven`, after 1 R) produced the same trades
  and balances as trailing off, so the submitted document ships with the trail
  disabled and asks nothing of that code path.
- **No shorting, no leverage.** Long only, cash account, market orders only;
  the simulator's default fill and fee model applies (fees are a large drag on
  a 0.37 % result).
- **AI assistance.** Yes: this submission was prepared with AI assistance for
  the strategy document, configuration and this README. The Engine build, data
  generation, validation and backtest reported here were actually run with
  the commands above and the numbers were read back from the produced
  `result.json`.
- **Submission by:** `qq378678345-ship-it` (GitHub handle), submitted as a PR
  against the upstream repository as required by the hackathon rules.
