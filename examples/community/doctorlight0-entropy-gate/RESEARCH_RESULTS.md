# Entropy Gate research status and synthetic observations

## Research objective

Determine whether permutation entropy filtering improves the quality and risk-adjusted performance
of positive 24-hour momentum trades after fees and realistic execution assumptions.

This document reports only verified synthetic observations and project status. It does not report
real-market performance.

## Hypothesis

Entropy filtering may reduce trades during relatively random price movements and persistence may
avoid isolated structured readings. These hypotheses remain untested on a legally usable historical
BTCUSDT/BTCUSD dataset.

## Method

All variants share 1-hour candles, long-only exposure, 24-hour momentum, ATR risk sizing,
daily-loss protection, starting capital, fee settings, and position restrictions. The baseline
adds no entropy gate. Variant B requires entropy at or below threshold. Variant C additionally
requires persistence and may exit after entropy deterioration.

## Permutation entropy

The implementation ranks values inside overlapping embeddings and normalizes Shannon entropy by
the logarithm of embedding-factorial patterns. Stable chronological tie-breaking is used.

## Risk management

Default target risk is 0.5% of account equity. Quantity is the lesser of risk-sized quantity and
fee-inclusive affordable quantity, subject to instrument quantity/notional constraints. Stops
are ATR-distance stop-market orders.

Known limitations:

- Partial entry-fill, rejected/canceled-order, and stop-race behavior has not been exhaustively
  integration-tested in a dedicated Entropy Gate test suite.
- Daily loss uses realized PnL change plus unrealized PnL change from the UTC day start and is
  not fully engine-integration-tested.

## Synthetic data

The deterministic test console covers linear up/down trends, alternating prices, random movement,
and structured-to-random changes. The 26 deterministic checks pass.

The 5,000-bar random-walk MarketArchive smoke test produced:

- Momentum baseline: 31 orders, 83 fill records, 10 positions in the prior corrected rerun
  (9 closed, 1 open; zero faulted strategies).
- Entropy filter: zero trades.
- Persistence: zero trades. Both entropy variants also completed with zero faulted strategies.

The random-walk fixture had entropy mostly around 0.909–0.999 and no entropy at/below 0.65,
so zero entropy-filter trades were consistent with the configured gate. These are synthetic
observations, not evidence of market edge.

## Real-data status

No real-market backtest has been run and no real-market performance is claimed.

Binance Data Collection was investigated. A temporary 2025-01-01 official archive passed checksum
and conversion mechanics for 24 rows. Redistribution is not cleared under the reviewed Vision
Dataset Terms/FAQ. No dataset or converted archive is committed or published.

No suitable redistributable data with explicit open/research/commercial and redistribution terms
was established during this pass. Private-research use may be possible under a source's terms,
but that is not equivalent to repository redistribution.

## Required real research before conclusions

Before comparable real results can be reported:

1. obtain data rights sufficient for the intended use;
2. validate the full hourly dataset and missing/duplicate policy;
3. select development, validation, and out-of-sample periods before parameter decisions;
4. run identical three-variant configurations;
5. record fees, fills/slippage assumptions, starting balance, catalog revision, engine commit,
   source checksum, and date range;
6. compare trade count, PnL after fees, drawdown, Sharpe/Sortino, win/loss metrics, exposure,
   and holding period.

## Conclusions

The implementation is technically suitable for further controlled research, and synthetic logic
checks pass. Entropy's contribution cannot be concluded from synthetic or random-walk smoke tests.
Real-market conclusions are blocked by dataset rights and unavailable validated historical research.
