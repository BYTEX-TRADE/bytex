# Entropy Gate phase 2 audit

This report distinguishes implementation findings from synthetic smoke-test behavior.
No real-data performance is claimed.

## Baseline missing-trades investigation

The original synthetic random-walk baseline submitted orders but created no positions.
The logs showed `OrderSubmitted` followed by `OrderRejected(..., insufficient balance)`.
The result's `orders` array contained 2889 rejected orders and `fills` was empty.

Root cause: sizing was capped from quote free balance as `free / close`, but did not reserve
taker commission in the cash-account affordability calculation. The rounded quantity could
therefore require slightly more quote-currency cash than the exchange accepted after commission.
The 2889 submissions were caused by `OnOrderRejected` clearing `_entryPending`, so the flat
strategy could retry on subsequent bars.

Fix: market affordability now includes `1 + takerFee`, and account equity now includes quote
cash plus base holdings valued at the decision close. Revision bars are ignored. The corrected
rerun produced baseline fills and positions.

Corrected rerun summary: 31 baseline orders, 83 fill records, 10 positions (9 closed, 1 open),
and 19 filled / 11 canceled / 1 partially filled order statuses. Entropy-filter and persistent
variants remained at zero trades.

## Entropy variants

The original random-walk catalog's 48-return permutation entropy was 0.9092–0.9989
(average 0.9789), with no values at or below 0.65. It was therefore legitimate to reject
entropy-gate entries. The random walk also had 2854 bars with positive 24-hour momentum, but
zero bars satisfying both positive momentum and entropy <= 0.65.

No variant bug was identified for this no-trade outcome. Persistence adds a three-bar
structured streak and did not receive an eligible streak. The implementation's warmup,
momentum lookback, entropy lookback, threshold, and persistence checks are evaluated only
after the corresponding buffers are ready.

## Deterministic synthetic datasets

The catalog tool can generate `up`, `down`, `alternating`, `random`, and `regime` datasets.
The deterministic test harness covers:

- persistent up trend: structured and eligible for all variants;
- persistent down trend: no positive-momentum entries;
- random: entropy filter rejects;
- alternating: momentum-neutral for the 24-hour test lookback;
- regime: exercises structured and random segments.

These tests are logic tests, not performance claims.

## Risk and lifecycle audit

- 0.5% sizing is based on account equity and ATR * stop multiple per unit.
- Quote notional affordability includes taker commission.
- Spot maximum quantity and minimum quantity/notional constraints are checked.
- ATR stop is submitted as reduce-only stop-market after the entry is closed.
- Position and open-order guards prevent overlap and duplicate entry submission.
- UTC day rollover snapshots realized/unrealized PnL and quote/base-valued account equity.
- Strategy stop cancels orders and closes positions.
- `Bar.IsRevision` bars are ignored.
- Synthetic catalog instrument fees are 0.1% maker/taker; no separate slippage model is
  configured in the backtest JSON. OHLC-path fill behavior comes from the engine.

Potential audit follow-ups, not silently changed:

- The daily-loss implementation should be integration-tested against actual account events.
- Partial entry-fill handling should be exercised against fills that remain open.
- Stop replacement and stop-fill/position-close races need dedicated engine integration tests.
- The synthetic random-walk backtest should not be used as research evidence.

## Result reporting

The engine result JSON contains:

- order status arrays and 83 baseline fill records;
- 10 positions;
- closed/open position counts;
- fees, PnL, drawdown, and equity curves.

The entropy-filter and persistent result JSONs contain meaningful zero-trade reports.
No trades were fabricated.

## Verification

The final strategy and synthetic catalog projects build. The entropy/deterministic test
console has 26 passing checks. The corrected synthetic baseline rerun creates fills and
positions; entropy variants remain zero-trade runs for the random-walk fixture.
