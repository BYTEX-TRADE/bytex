# Depeg strategy

<p align="center">
  <img src="assets/logo.png" alt="Depeg strategy logo" width="160">
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache--2.0-blue.svg" alt="License Apache-2.0"></a>
  <img src="https://img.shields.io/badge/BYTEX-Community%20strategy-purple" alt="BYTEX Community strategy">
  <img src="https://img.shields.io/badge/Strategy-JSON%20document%20v2-teal" alt="Strategy JSON document v2">
  <img src="https://img.shields.io/badge/Validate-passing-brightgreen" alt="documents validate passing">
  <img src="https://img.shields.io/badge/Timeframes-1m%20%7C%2015m%20%7C%201h%20%7C%2024h%20%7C%207d%20%7C%201M-blue" alt="Timeframes">
  <img src="https://img.shields.io/badge/Evidence-160%20records%20%7C%209%20stablecoins-orange" alt="Evidence 160 records 9 stablecoins">
  <img src="https://img.shields.io/badge/Backtest-reproducible-brightgreen" alt="Backtest reproducible">
  <img src="https://img.shields.io/badge/Market-USD1%2FUSDT%20Binance-yellow" alt="Market USD1 USDT Binance">
</p>

**A stablecoin depeg guard for the BYTEX trading engine.**
**BYTEX Community strategy track entry by Agozie180.**

## Submission summary (short version)

- **Idea:** a stablecoin depeg guard for a holder. Exit early in tiers
  when the market price breaks away from the $1 peg, re-enter only
  after peg recovery holds. Loss-reduction, not profit, and not a
  guarantee of exit at par.
- **Market:** USD1/USDT spot on Binance in the backtest; starting
  balance 10,000 USD1, 0 USDT.
- **Timeframes:** 1m fast exit trigger, 15m and 1h backup,
  24h (1d), 7d (1w) and 1M (1mo) peg-regime context.
- **Risk rules:** A price below 0.995 USDT requests a reduction by one
  tier (5,000 USD1 initially). Below 0.990, request a full exit. A day,
  week or month close below 0.995 also requests a full exit. Either sale
  can be followed by recovery and re-entry. The account is spot cash.
- **Backtest:** `backtest.json` plus `result.json` (engine output).
  The historical run produced
  3 orders, ending 9,810.31 USD1 + 89.23630686 USDT, fees
  19.71205164 USDT.
- **Validation:** `bytex documents validate` passes for
  `strategy.json` (valid, 2 explained warnings: tick evaluation cost
  and `NO_EXIT`, because exit is tiered sells in phases).

## How orders work

The guard starts with a settled USD1 balance. It submits market sells
on the first qualifying tick, 1m, 15m or 1h close. A gap through both
thresholds requests both tiers. Once triggered, the sell request stays
active even if price rebounds.

Set `tierQuantity` to half the **initial** holding before starting.
Keep it fixed for that run. BYTEX records sales of starting inventory
as a short position in its fill ledger. A 9,810.31 USD1 buyback after
selling 10,000 leaves 189.69 net units sold. The engine can trim the next
sell to that amount. This is why the document checks the quantity after
fills and can send more than two orders.

Every two primary bars, the guard checks for outstanding sales against
the ledger. A partial exit targets at least one tier of net sales and
a full exit targets twice the tier. When BYTEX trims a sale, the guard
requests the remaining difference. Execution may take several minutes
and later fills can be worse. This calculation assumes a dedicated
account, the stated initial inventory, no outside trades or transfers,
and fees paid in USDT. It cannot reconcile external balance changes.

After either target is reached, re-entry requires 1,440 primary bars
since the latest sale fill, 60 consecutive 1m closes at or above 0.999,
15m and 1h closes at or above 0.999, day, week and month closes at or
above 0.998 and a current price at or above 0.999. The buy uses 99% of
free USDT. The guard waits for the buy to finish before resetting.

## BYTEX historical replay

Real Binance archive data, USD1/USDT spot, October–November 2026,
all six timeframes. October is the normal period; November contains
the 28 Nov depeg to $0.94.

- **October (normal): zero trades.** Minimum 1m close 0.99889, never
  below the $0.995 tier. False-exit cost in this window: zero.
- **28 Nov 2026:** sold 5,000 USD1 at **0.99488** (06:30:59 UTC, 1m
  close broke 50 bps), sold 5,000 at **0.98722** (06:41:59 UTC, 100 bps
  tier), bought back 9,810.31 USD1 at 0.99910–0.99915 after peg
  recovery and the 24h cooldown (29 Nov, from 10:49:59 UTC).
- **Ending balances:** 9,810.31 USD1 + 89.23630686 USDT. Total fees
  19.71205164 USDT. Valued at the final close (0.99999): **9,899.45
  USDT** against 10,000 at par. 3 orders, 11 fills, 95,232 bars.
- **Comparison:** holding marked **9,400 USDT** at the $0.94
  trough; the guard had already received 9,900.59 USDT after sell
  fees. But USD1 recovered, so holding to the end was worth 9,999.90
  USDT and the guard **cost 100.45 USDT** versus waiting in this V-shaped depeg.

Engine per-currency maximum drawdown: 597.56595594 USDT and 0 USD1
(USDT equity starts at 0, so this is not a portfolio drawdown
percentage). Two backtests produced identical figures
(only timing fields differ). `result.json` is the engine's own output.

The engine reports a residual short position of 189.69 USD1 from
net fills. Account balances above include the starting inventory.

## Reproduce it

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Data: Binance
public archive (`data.binance.vision`), USD1USDT spot klines 2026-10
and 2026-11 at 1m, 15m, 1h, 1d, 1w, 1mo. Bar timestamps are Binance
close times, so a bar is only seen once closed. Fees 0.1% maker/taker
(stated assumption in `usd1usdt-instrument.json`; venue instrument
fetch was geo-blocked, HTTP 451, so the instrument is supplied here).
Fills are the engine's simulated bar-path fills; no extra slippage
model. No seed: deterministic. Raw data is not redistributed;
`fetch-data.sh` downloads it and verifies Binance `.CHECKSUM` files
(12/12 SHA-256 verified for the submitted run; pinned hashes in
`evidence/engine-checksums.txt`).

The final weekly candle closes on 6 December 2026. Minute bars end
on 30 November. The engine reports the later endpoint.

Copy `examples/community/Agozie180-depeg-strategy/` into a clean
BYTEX checkout at the revision above if needed. Run from that checkout
with .NET 10, sh, curl, unzip and sha256sum. Use an empty catalog.

```sh
sh examples/community/Agozie180-depeg-strategy/fetch-data.sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Agozie180-depeg-strategy/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Agozie180-depeg-strategy/backtest.json \
  --output ./reports
```

Expected: validation passes with two explained warnings (`NO_EXIT`, tick evaluation);
backtest ends at 9,810.31 USD1 + 89.23630686 USDT, fees
19.71205164 USDT, matching `result.json`. Run it twice: figures are
identical.

## Additional checks and limits

Run the offline regression checks after building the CLI in Debug mode.
They use Python 3 and temporary synthetic catalogs.

```sh
python3 examples/community/Agozie180-depeg-strategy/test_strategy.py src/Bytex.Cli/bin/Debug/net10.0/bytex.dll
```

The tests cover threshold equality, recovery from a partial sale and
repeated exits after gradual and sudden drops. See `verification.md`.
The separate Python simulation in `evidence/` covers 20 windows across
nine coins. Its 160 rows reuse windows with different settings. See
`evidence/summary.md` for the assumptions and results.

- The historical test uses bars. Tick behavior and live orders are unverified.
  A bad tick can trigger a sale. Slow candles can delay re-entry.
- Price is measured against USDT. Converting to USDT retains its peg risk.
- The tests cannot establish fills during a venue outage or in a thin market.
  Rejection, cancellation or interrupted feeds can leave exposure.
- The validator reports `NO_EXIT` because the guard uses market orders
  instead of a dedicated risk exit node. Check consent requirements before
  running. The tick warning concerns data availability and evaluation cost.

## Author and disclosure

Agozie180. AI assistance was used for the strategy, documentation,
tests and verification. Apache License 2.0. See `LICENSE`.
