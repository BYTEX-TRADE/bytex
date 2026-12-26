# Entropy Gate

> “Most bots predict direction. Entropy Gate first asks whether there is any structure worth trading.”

Entropy Gate is a research-driven, long-only C# strategy for the Bytex open-source trading engine.
The strategy asks whether recent returns have sufficiently low permutation entropy, confirms positive
24-hour momentum, and only then considers a risk-sized entry.

This repository is not proof of profitability. Synthetic validation and real-market research are
separated explicitly.

## Objective

The research question is whether permutation entropy improves the quality of momentum trades after
fees and realistic execution assumptions. The project provides three variants for an isolated
comparison:

| Variant | Momentum | Entropy filter | Persistence | Deterioration exit |
|---|---:|---:|---:|---:|
| Momentum baseline | Yes | No | No | No |
| Momentum + entropy | Yes | Yes | No | No |
| Momentum + entropy + persistence | Yes | Yes | Yes | Yes |

## How it works

1. Rolling closes produce log returns.
2. Permutation entropy is calculated over the configured return lookback.
3. Long-only 24-hour momentum must be positive.
4. Entropy-filter variants require entropy at or below the configured threshold.
5. Persistent-regime variant requires a configured structured streak and can exit on entropy
   deterioration above threshold.
6. Entry quantity targets 0.5% of account equity at ATR*stop-multiple risk.
7. A reduce-only ATR stop is attached after entry fills.
8. UTC daily-loss, position, open-order, and entry-rejection guards limit unintended exposure.

## Implementation and architecture

- [EntropyGate.cs](src/EntropyGate/EntropyGate.cs):
  typed strategy, variants, sizing, lifecycle, stops, and daily loss gate.
- [PermutationEntropy.cs](src/EntropyGate/PermutationEntropy.cs):
  normalized permutation entropy.
- [EntropyGatePlugin.cs](src/EntropyGate/EntropyGatePlugin.cs):
  custom Bytex strategy provider.
- [prepare_binance_data.py](tools/prepare_binance_data.py):
  licensing-gated official-data acquisition/conversion pipeline.

The project uses Bytex's `Strategy<TConfig>`, `RegisterIndicatorForBars`, `SubscribeBars`,
`OrderFactory`, `Portfolio`, `ICache`, and custom `IPlugin`/`IStrategyProvider` integration.

## Requirements

- Repository .NET SDK: 10.0.403 or a compatible installed SDK.
- Bytex CLI at `src/Bytex.Cli`.
- Python 3 for the historical-data helper (only needed for real-data preparation).

## Build and tests

From the repository root:

```sh
dotnet build examples/community/doctorlight0-entropy-gate/src/EntropyGate/EntropyGate.csproj
dotnet build examples/community/doctorlight0-entropy-gate/tools/SyntheticCatalog/SyntheticCatalog.csproj
dotnet run --project examples/community/doctorlight0-entropy-gate/tests/EntropyTests/EntropyTests.csproj
python3 -m py_compile examples/community/doctorlight0-entropy-gate/tools/prepare_binance_data.py
```

Current deterministic console result: 26 checks passed, 0 failed.

## Synthetic plugin and backtest

From the repository root, build the strategy and its Bytex project references, then stage the
plugin assembly and the two Bytex runtime assemblies in one plugin subdirectory:

```sh
dotnet build examples/community/doctorlight0-entropy-gate/src/EntropyGate/EntropyGate.csproj
mkdir -p examples/community/doctorlight0-entropy-gate/plugins/entropy-gate
cp examples/community/doctorlight0-entropy-gate/src/EntropyGate/bin/Debug/net10.0/EntropyGate.dll \
  examples/community/doctorlight0-entropy-gate/plugins/entropy-gate/
cp src/Bytex.Core/bin/Debug/net10.0/Bytex.Core.dll \
  examples/community/doctorlight0-entropy-gate/plugins/entropy-gate/
cp src/Bytex.Indicators/bin/Debug/net10.0/Bytex.Indicators.dll \
  examples/community/doctorlight0-entropy-gate/plugins/entropy-gate/
```

Generate the synthetic catalog:

```sh
dotnet run --project examples/community/doctorlight0-entropy-gate/tools/SyntheticCatalog/SyntheticCatalog.csproj -- \
  /tmp/entropy-gate-catalog 5000 7
```

Use a fresh destination (or choose another path if that directory already exists). This
deterministically generates the same 5,000-bar random-walk fixture used by the backtest. MarketArchive
may assign a new revision/segment filename on each generation; the generated instrument and candle
content are reproducible. The checked-in `catalog-synthetic/` is that fixture and is what
`backtest.json` references.

Run the three synthetic variants:

```sh
dotnet run --project src/Bytex.Cli -- \
  --plugins ./examples/community/doctorlight0-entropy-gate/plugins \
  backtest --config ./examples/community/doctorlight0-entropy-gate/backtest.json \
  --output ./examples/community/doctorlight0-entropy-gate/reports
```

The successful backtest resolves `providerId: entropy-gate` from the staged plugin, which also
verifies plugin discovery and strategy-provider registration.

The synthetic random-walk run is a smoke test, not real performance. The verified baseline
produced 31 orders, 83 fill records, and 10 positions (9 closed, 1 open); both entropy-filter
variants produced zero orders, fills, and positions, consistent with this random fixture's high
entropy. All three runs completed with zero faulted strategies. Synthetic PnL must not be
presented as BTCUSDT performance or evidence of profitability.

## Real historical data

No real BTCUSDT dataset is included or redistributed. Binance Data Collection was investigated,
but redistribution is not cleared under the reviewed Vision Dataset terms/FAQ. A temporary
single-day official archive was used only to validate acquisition and Bytex conversion.

See:

- [AUDIT.md](AUDIT.md)
- [REAL_DATA_RESEARCH.md](REAL_DATA_RESEARCH.md)
- [DATA_LICENSE.md](DATA_LICENSE.md)
- [RESEARCH_RESULTS.md](RESEARCH_RESULTS.md)
- [real-data pipeline README](tools/README-real-data.md)

Do not run or publish real-market performance claims until a legally usable dataset and all
three comparable backtests are available.

## Recorded synthetic environment

- Engine commit captured during development: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
- Synthetic venue: `SIM`, cash/netting
- Starting balances: `100000 USDT`, `10 BTC`
- Synthetic instrument fees: 0.1% maker/taker
- Execution: Bytex `ohlcPath`
- Random seed: `7`
- No separate slippage model is configured in `backtest.json`

## Limitations

This is research software, not a guarantee of profitability or a live-trading recommendation.
Risk-sizing and daily-loss behavior have not been treated as complete until engine integration
tests cover partial fills, rejects, cancellation races, and stop fills. No real-market result is
claimed.
