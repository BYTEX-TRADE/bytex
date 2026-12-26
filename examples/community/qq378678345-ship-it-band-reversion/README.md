# EMA-gated lower-band reversion

A long-only mean-reversion strategy that only buys a washout while the market is
still in an uptrend. The hypothesis is that a sharp, short-horizon flush below the
lower Bollinger band is more likely to snap back to the mean when the larger
trend is up, and that the snap-back can be traded with a defined risk.

## Market and input

- **Instrument:** `SIM/BTCUSDT` synthetic perpetual-style market in the Engine's
  built-in simulator (one netting cash account).
- **Candle timeframe:** 1-minute bars (`minute/1`), 5,000 bars covering
  2025-01-01T00:00Z (first bar open) to 2025-01-04T11:20Z.
- **Inputs used:** candle close, high, low (from the bar series only; no order
  book, no funding, no liquidation modelling beyond the Engine defaults).
- **Starting balances:** 1,000,000 USDT and 10 BTC (BTC is the quote-side
  inventory of the simulator; the strategy trades BTCUSDT only).

## Trading idea and rules

Indicators (all on 1-minute closes):

| Indicator | Setting | Role |
| --- | --- | --- |
| EMA | 200 bars | Regime filter: only long above the EMA |
| Bollinger Bands | 20 bars, 2.5 sigma | Entry reference (lower band) and target (middle band) |
| RSI | 3 bars | Washout filter |
| ATR | 14 bars | Stop distance and position sizing |

**Entry (all three must be true on the same bar close):**

1. The close crosses below the lower Bollinger band (bar-close confirmed).
2. RSI(3) is below 20.
3. The close is above the 200-bar EMA (trend gate).

When the 3-condition gate fires and the account is flat, a market **buy** order
is placed once per signal (`onlyWhenFlat: true`).

**Exit and risk:**

- **Stop:** 2.5 x ATR(14) below the entry price (checked against the bar low
  while the position is open).
- **Target:** 1.5 R, i.e. 1.5 times the initial stop distance above the entry.
- **Time stop:** 120 bars after entry (about two hours on 1-minute bars).
- **Trailing:** off for this submission (`trail.enabled: false`).
- **Sizing:** risk 1% of the account balance per trade (`riskPercent: 1`),
  with the notional capped at 10% of the balance (`maxPercentOfBalance: 10`).
  Position size is therefore `balance * 1% / (2.5 * ATR)`.

Every parameter above is exposed as a document parameter in
`strategy.json` so a reviewer can override it without editing nodes.

## Files

| File | Purpose |
| --- | --- |
| `strategy.json` | Engine v2 strategy document (`band-reversion-trend-gate`) |
| `backtest.json` | Backtest configuration for the Engine (`bytex.document` strategy over the SIM venue) |
| `result.json` | The Engine's JSON result from that configuration (this directory's run) |

## How to reproduce

Use the .NET SDK required by `global.json` (10.0.100 or newer feature band; the
result below was produced with 10.0.405 on Windows 11) and run everything from
the repository root.

1. Generate the synthetic data catalog (this is what `backtest.json` points at):

   ```sh
   dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
   ```

   This writes 5,000 one-minute bars for `SIM/BTCUSDT` from the example
   generator's seeded random walk: starting price 50,000 USDT, seed 7, first bar
   at 2025-01-01T00:00Z. The data is fully synthetic and reproducible; no market
   data needs to be downloaded or licensed.

2. Validate the strategy document (structure and rules):

   ```sh
   dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/qq378678345-ship-it-band-reversion/strategy.json
   ```

   Adding `--catalog ./catalog` also checks the document against the
   instruments and coverage in the catalog. Expected: `valid (0 warnings)`.

3. Run the backtest:

   ```sh
   dotnet run --project src/Bytex.Cli -- backtest --config examples/community/qq378678345-ship-it-band-reversion/backtest.json --output ./reports
   ```

   The Engine writes `reports/community-band-reversion/result.json` plus the
   CSV exports (`orders.csv`, `fills.csv`, `positions.csv`, `equity_USDT.csv`)
   and a `tearsheet.html`. The submitted `result.json` is the output of this run.

Engine version: upstream `BYTEX-TRADE/bytex` commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8` ("Document hackathon claims,
eligibility and track awards"). Results are deterministic for the same commit,
catalog and configuration; re-running the commands above reproduces the
figures below.

## Results

Run id `community-band-reversion`, strategy `BandReversion-001`, 5,000 bars
evaluated in about 0.55 s. Currency is USDT; the BTC leg is reported by the
Engine but untouched in value (10 BTC start, 10 BTC end).

| Figure | Value |
| --- | --- |
| Iterations (bars processed) | 5,000 |
| Orders | 68 |
| Fills | 173 |
| Closed positions | 22 (12 winners, 10 losers) |
| Win rate | 54.5 % |
| USDT starting balance | 1,000,000.00 |
| USDT ending balance | 1,000,142.87073548 |
| Net PnL | +142.87073548 USDT (+0.0143 %) |
| Realized / unrealized PnL | +142.87073548 / 0.00 |
| Commissions paid | 4,405.32941175 USDT |
| Maximum drawdown | 1,733.50481253 USDT (0.17 %) |
| Sharpe / Sortino | 0.47 / 0.76 |
| Profit factor | 1.03 |
| Expectancy per closed position | +6.49 USDT |
| Average winner / loser | +371.08 / -431.01 USDT |
| Largest winner / loser | +435.60 / -522.52 USDT |
| Average trade duration | 3,477 s (about 58 minutes) |

Quick places to check in `result.json`: `trades.closedPositions` = 22,
`trades.winRate` = 0.5454..., `accounts` USDT `endingBalance` =
1000142.87073548 and `totalCommissions` = 4405.32941175,
`accounts` USDT `maxDrawdown` = 1733.50481253. Per-trade detail is in
`reports/community-band-reversion/positions.csv` and the 173 fill rows are in
`reports/community-band-reversion/fills.csv`.

How to read the result honestly: the strategy is only slightly profitable
after fees. It paid 4,405.33 USDT of commissions; with net PnL of +142.87 USDT
that implies roughly +4,548 USDT before fees, so commissions consumed about
97 % of the gross edge. The win rate (54.5 %) is above one half, but average
losers (-431.01 USDT) are larger than average winners (+371.08 USDT) because
the 1.5 R target is hit less often than the 2.5 ATR stop. The sample (22 trades
over 3.5 days of one synthetic instrument) is far too small to claim a durable
edge.

## Limitations and notes for reviewers

- **Synthetic data only.** The 5,000-bar catalog is the example project's
  seeded random walk; it is not BTCUSDT market data and says nothing about
  live performance. The trend gate, RSI threshold and target were chosen after
  a small parameter sweep on this same sample (see below), so the positive
  net figure is in-sample and should be treated as an engineering
  demonstration, not evidence of profitability. No out-of-sample test was
  done.
- **Parameter sweep.** We compared a handful of variants on the same catalog
  (stops of 1.5 and 2.5 ATR; targets of 1R, 1.5R, 2R or the middle band; trail
  on or off). Those variants produced 38-55 trades, 3.6-39.1 % win rates and
  net losses of 6,863 to 10,187 USDT on the 1,000,000 USDT account. The
  submitted combination (RSI(3) < 20, 2.5 sigma bands, 2.5 ATR stop, 120-bar
  time stop, 1.5 R target, no trail) was the only one that finished positive:
  22 trades, 54.5 % wins, +142.87 USDT. In a side comparison with the same
  entry and stop where only `trail.enabled` changed (`true` vs `false`, with
  `to: breakeven`), the reported trades, win rate and ending balance were
  identical; we therefore ship the trail disabled and would welcome guidance
  on whether that trail configuration is expected to be a no-op on these bars.
- **No leverage / no shorting.** Long only, cash account, no margin, no
  funding. Orders are market orders and the simulator's default fill/fee model
  applies (see `backtest.json`; fees are the dominant drag).
- **AI assistance.** Yes: this submission was prepared with AI assistance for
  the strategy document, configuration and this README. The Engine build, data
  generation, validation and backtest reported here were actually run with the
  commands above and the numbers were read back from the produced
  `result.json`. The strategy logic and parameter choices were reviewed by the
  submitter.
- **Submission by:** `qq378678345-ship-it` (GitHub handle), submitted as a PR
  against the upstream repository as required by the hackathon rules.
