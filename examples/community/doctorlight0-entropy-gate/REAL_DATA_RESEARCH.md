# Phase 3: real historical-data research

## Source comparison

| Candidate | BTC pair/timeframe | Reproducibility | Commercial-use clarity | Redistribution clarity | Decision |
|---|---|---|---|---|---|
| Binance Data Collection | BTCUSDT spot, 1h archives | Official URLs/checksums | Restricted; separate commercial permission outside permitted scope | Not cleared; bulk/raw hosting and redistribution restricted | Private pipeline validation only; not repository redistribution |
| Kraken public OHLC API/download | BTC/USD 1h availability depends endpoint/range | Public/reproducible API | Terms/legal documents require case-specific review | Not established in this pass | Candidate requiring explicit redistribution review |
| CoinGecko API | BTC/USD 1h depends plan/history | API reproducibility | Plan/API terms apply | Not established in this pass | Candidate requiring license and plan review |

No candidate has yet been established as suitable for redistribution in this open-source
project with all terms and historical coverage verified. This table is not legal advice.

## Deterministic behavior verification

The Entropy Gate deterministic test console was rerun. All 26 checks passed, including:

- a persistent linear up-trend is structured and eligible for the filter/persistence variants;
- a persistent down-trend has no positive-momentum entries;
- random movement is rejected by the entropy filter;
- alternating movement is not treated as a positive 24-hour momentum fixture;
- a structured-to-random regime-change dataset exercises both segments.

These are synthetic logic checks, not real performance evidence.

## Binance official repository

Candidate source: Binance Data Collection, the official public historical repository:

- https://data.binance.vision/
- repository: https://github.com/binance/binance-public-data
- documented daily/hourly K-line URL pattern:
  `https://data.binance.vision/data/spot/daily/klines/BTCUSDT/1h/BTCUSDT-1h-YYYY-MM-DD.zip`

An official 2025-01-01 URL was available and checksum-published. A temporary
2025-01-01 archive was downloaded outside the repository for pipeline validation.
The archive SHA-256 matched the official checksum.

Temporary pipeline validation:

- source archive: `BTCUSDT-1h-2025-01-01.zip`
- official checksum/ZIP SHA-256:
  `8077644eb5088200969b135d7046ba777281be303fa32aceff28fe3baeaa5873`
- normalized CSV SHA-256:
  `754f5e42b5a766fc749ba321b1940e5193f0439a8bdb9f6d81051b7af85f96fc`
- imported rows: 24
- duplicates: 0
- missing hourly candles: 0
- invalid OHLCV rows: 0
- retrieval timestamp: `2026-12-26T00:25:00Z`
- timezone: UTC
- instrument: `bx-market:v2/BINANCE/BTCUSDT`
- timeframe: 1 hour

This proves pipeline mechanics for one official day only; it is not sufficient for
real historical backtesting.

## Licensing finding

Redistribution status: **not cleared**.

The reviewed Binance Vision Dataset Terms (Version 1.1, updated 2026-12-21) state that
datasets are provided under CC BY-NC-SA 4.0 plus additional terms. The terms and FAQ:

- permit certain non-commercial research and personal non-third-party trading uses;
- distinguish commercial use from personal trading;
- prohibit hosting the datasets for others to download, including authenticated hosting;
- say raw bulk archive downloads and raw K-line exports differ from publishing aggregate
  charts/results;
- do not authorize redistribution/resale under the personal-trading permission;
- require appropriate attribution and ShareAlike handling for redistributed derivative work.

The repository is Apache-2.0 licensed, but that license does not grant rights to Binance
data and should not be interpreted as clearing dataset redistribution. Because redistribution
rights and the interaction of Apache-2.0, CC BY-NC-SA 4.0, and this open-source submission
remain unclear, no dataset or converted MarketArchive is committed or published.

This is a legal/licensing finding, not legal advice. Written clarification or a separate
data license would be needed before redistribution.

## Pipeline

Added `tools/prepare_binance_data.py`, with a dry-run and licensing acknowledgment gate:

- official URL generation;
- separate raw archive/checksum storage;
- separate normalized CSV and manifest storage;
- official checksum verification;
- ZIP extraction;
- timestamp unit handling (microseconds for 2025+, milliseconds for older dates);
- normalized microsecond CSV;
- duplicate, ordering, gap, OHLCV, and missing-candle checks;
- Bytex instrument creation and `catalog import-csv`;
- source manifest with source, range, retrieval time, checksums, and licensing status.

Raw official archives and temporary converted/catalog data remain in `/tmp` for this
validation and are not in the repository.

## Real backtests

No real-data three-variant backtest was run. One official day is insufficient for
strategy warmup and research. Identical three-variant configurations should not be
claimed or reported as completed until a sufficiently long redistribution-cleared or
legally obtained dataset and catalog are available.

## Next steps

1. Obtain written Binance/licensing clarification or a written enterprise/data license
   if repository redistribution is required.
2. If redistribution remains prohibited, keep data private/local and publish only results
   allowed by applicable terms, or use a dataset with explicit redistribution rights.
3. Once a legally usable dataset is available, run integrity checks for the full range.
4. Create catalog snapshots/revisions and record inventory checksums.
5. Prepare identical three-variant real-data configs (same dataset, fees, fills, balance,
   execution assumptions, and run period).
6. Run all three variants and only then report real-market performance.
