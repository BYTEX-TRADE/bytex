# Moving to Engine 1.0.1

Engine 1.0.1 implements the V2 API. Projects on the 0.11.0 source line
already use the V2 vocabulary. Rebuild plugins, review the exported
[API snapshots](../api/) and regenerate reference backtests when upgrading.
The conversion instructions below apply to older documents and archives.

## Checking replay results

A candle-close market order uses the close and half of the distance to
the adverse extreme when slippage applies. A buy moves toward the high
and a sell toward the low. Paper uses executable quote or book liquidity
when available. Sizing uses the signal price. Check filled value and
commission separately from the estimate in reports.

Check partial exits and order reports when comparing runs across versions.
Version 1.0.1 carries fractional realized amounts through partial closes,
continues triggered stops across candles when liquidity runs out and
resets consecutive-close counters on strategy phase changes. Fills at the
same timestamp follow execution order in reports. The
[reference backtests](../examples/reference/README.md) show how these
rules affect the sample strategies.

Keep the exact Engine version and input content for historical comparisons.
Archive revisions identify a captured view. A logical input hash tracks
the actual candles consumed, including warm-up. Reacquiring identical
candles may change the storage revision while retaining the input hash.

## Venue metadata

Binance Spot declares a separate order execution WebSocket origin in
`VenueFamily.ExecutionWsBase`. Continue to use `WsBase` for market data.
The `bytex venues --json` output omits `executionWsBase` when the value
is null. Readers that reject unknown properties must allow this optional
field. For .NET readers, use `BytexJson.Options` for wire messages and
reserve `BytexJson.Strict` for hand-authored configuration.

## Source and configuration

MarketArchive replaces ParquetDataCatalog; MarketKey replaces InstrumentId;
CandleSeries/SamplingRule/SamplingMethod/CandleOrigin replace the old bar identity
types. Origins are Provider and Computed. EventTime and CreatedTime replace the
old timestamp property names. TradingRuntime, ModuleHost, RuntimeModule,
MarketDataService, OrderCoordinator, OrderPolicy, OrderSchedule and TwapSchedule
replace the former runtime/host/module/engine/schedule vocabulary.

JSON uses tradingRuntime/moduleHostId, marketKey/candleSeries, and document
schemaVersion 2.0 with candleSeriesDefinitions. Normal parsers reject old identity
strings; explicit conversion lives in the migration APIs and CLI. Bar bus topics
contain the new candle identity. Custom consumers must rebuild subscriptions.

Identities use `bx-market:v2/VENUE/<escaped-symbol>`,
`bx-candle:v2/VENUE/<escaped-symbol>/method/step/price/origin`, and
`bx-sampling:v2/method/step/price`. CLI CSV import uses `--candle-series`, not the
old option. Archive objects are opaque and manifest-backed; see
[Archive v2](concepts/archive-v2.md) for conversion, recovery and maintenance.

Rebuild plugins against Engine 1.0.1 and test them before deployment.
Compatibility depends on which types and members the plugin uses. Changes
to public names can prevent binaries from earlier versions from loading.

## Preserved contracts

Fixed-point monetary types and venue-native symbols are preserved. Databento
retains vendor field names such as `ts_event` and `instrument_id`. The
historical reconciliation strategy keeps its `EXTERNAL` identity. Human
audit records retain their persisted `actor` field and historical values
while local code uses `AuditIdentity`, `AuditContext` and `AuthoredBy`.

Historical conversion fixtures and change records intentionally show old
names. Use the conversion tools before loading legacy data.

## Upgrade checks

Retain the original catalog and strategy files. Verify the converted
artifacts separately, then replay fixed inputs and compare order and fill
sequences, fees, balances and reported profit and loss. Keep both engine
versions and the corresponding input hashes with the results.
