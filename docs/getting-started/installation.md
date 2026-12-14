# Installation

BYTEX targets .NET 10 and runs on Linux, macOS, and Windows (x64 and ARM64).

## Packages

Every release attaches its packages to its
[GitHub release](https://github.com/BYTEX-TRADE/bytex/releases) as `.nupkg`
files: download them and point a local feed at the folder, or build from source
and reference the projects directly. They are not on nuget.org yet; once they
are, add the packages you need to a project:

```bash
dotnet add package Bytex.Core        # engine and Strategy SDK (always)
dotnet add package Bytex.Indicators  # technical indicators
dotnet add package Bytex.Backtest    # backtesting
dotnet add package Bytex.Data        # Parquet catalog and CSV loaders
dotnet add package Bytex.Live        # live trading node, sandbox execution
dotnet add package Bytex.Adapters.Binance
dotnet add package Bytex.Adapters.Bitget
dotnet add package Bytex.Adapters.Bybit
dotnet add package Bytex.Adapters.Gate
dotnet add package Bytex.Adapters.Hyperliquid
dotnet add package Bytex.Adapters.Kraken
dotnet add package Bytex.Adapters.Kucoin
dotnet add package Bytex.Adapters.Okx
dotnet add package Bytex.Adapters.Databento
dotnet add package Bytex.Adapters.Tardis
dotnet add package Bytex.Persistence.Redis
dotnet add package Bytex.Persistence.S3
```

## Command-line tool

```bash
dotnet tool install --global Bytex.Cli
bytex --help
```

## From source

```bash
git clone <repository-url> bytex
cd bytex
dotnet build
dotnet run --project examples/Bytex.Examples -- backtest-ema-cross
```

The build needs the SDK's own prerequisites on the machine, ICU among them. On a
minimal Linux container without `libicu`, `dotnet build` stops at
`Determining projects to restore...` and prints no error, which reads like a hang
in this repository; installing `libicu` (or running the build in the Docker image
below) makes it proceed. The repository sets `InvariantGlobalization` for the
engine itself, so the culture handling of prices and dates is unaffected.

## Docker

```bash
docker build -t bytex .
docker run --rm bytex version
docker run --rm -v $(pwd)/data:/data bytex backtest --config /data/run.json
```

The image contains the CLI, the example strategies as a plugin, and the
example configurations under `/app/configs`.

## Credentials

Venue adapters read API keys from configuration or from environment
variables and never log them:

| Venue | Variables |
|---|---|
| Binance | `BINANCE_API_KEY`, `BINANCE_API_SECRET` |
| Bitget | `BITGET_API_KEY`, `BITGET_API_SECRET`, `BITGET_API_PASSPHRASE` |
| Bybit | `BYBIT_API_KEY`, `BYBIT_API_SECRET` |
| Gate | `GATE_API_KEY`, `GATE_API_SECRET` |
| Hyperliquid | `HYPERLIQUID_PRIVATE_KEY`, and optionally `HYPERLIQUID_ACCOUNT_ADDRESS` — this is a wallet key rather than an exchange-issued credential, so read that venue's page before holding one |
| Kraken | `KRAKEN_API_KEY`, `KRAKEN_API_SECRET` — but a spot key and a futures key are separate credentials in those same two variables, and neither works on the other platform |
| KuCoin | `KUCOIN_API_KEY`, `KUCOIN_API_SECRET`, `KUCOIN_API_PASSPHRASE` (optional `KUCOIN_API_KEY_VERSION`) |
| OKX | `OKX_API_KEY`, `OKX_API_SECRET`, `OKX_API_PASSPHRASE` |
| Databento | `DATABENTO_API_KEY` |
| Tardis | `TARDIS_API_KEY` |
