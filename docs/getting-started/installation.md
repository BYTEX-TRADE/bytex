# Installation

Use the **.NET 10 SDK** to build BYTEX or install the CLI. Check your SDK with
`dotnet --version`. The [CI workflow](../../.github/workflows/ci.yml) runs
on Ubuntu, Windows and macOS. For x64 or ARM64 deployments, test your
particular operating system and CPU combination with the adapters and
storage providers you use. Each CI job covers one runner architecture.

## Install the SDK

Install the .NET 10 SDK with a package manager, an installer or the official
install script, then check that `dotnet --version` prints a 10.0.x version.

| Platform | Route |
|---|---|
| Windows | `winget install Microsoft.DotNet.SDK.10`, or the [.NET 10 download page](https://dotnet.microsoft.com/download/dotnet/10.0) |
| macOS | the [.NET 10 download page](https://dotnet.microsoft.com/download/dotnet/10.0), which has installers for Apple silicon and Intel, or `brew install --cask dotnet-sdk@10` |
| Linux | your distribution's `dotnet-sdk-10.0` package if it provides one, [Microsoft's package feed](https://learn.microsoft.com/dotnet/core/install/linux), or the install script below |

Without administrator rights, use the install script instead:

```bash
curl -fsSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
bash dotnet-install.sh --channel 10.0
export PATH="$HOME/.dotnet:$PATH"
```

The `export` lasts only for the current terminal. To keep it, add the line
to your shell profile (`~/.bashrc` or `~/.zshrc`). Some tools also look for
`DOTNET_ROOT`, so set it to the same directory:
`export DOTNET_ROOT="$HOME/.dotnet"`.

On Windows, run `dotnet-install.ps1` from
`https://dot.net/v1/dotnet-install.ps1` with `-Channel 10.0`. The script
installs to `$HOME/.dotnet` on Linux and macOS and to
`%LOCALAPPDATA%\Microsoft\dotnet` on Windows, so add that directory to `PATH`
when it is not already there - as a user environment variable, so that new
terminals inherit it.

The download is about 240 MB on Linux and macOS and about 300 MB on
Windows, and it needs about 1 GB free while extracting. If `/tmp` is a
small tmpfs on Linux or macOS, point `TMPDIR` at a directory with space
before running the bash script.

On Linux without a package manager, also install the native libraries
Microsoft lists for your distribution, such as `libicu` and `libssl`
([.NET 10 dependencies](https://github.com/dotnet/core/blob/main/release-notes/10.0/dotnet-dependencies.md)).

The repository's `global.json` pins SDK `10.0.100` with
`rollForward: latestFeature`, so a later 10.0.x SDK such as `10.0.405` is
accepted. A .NET 11 SDK is not.

## From source

To try an example without waiting for a package feed, clone the public
repository and run a backtest on synthetic data.

```bash
git clone https://github.com/BYTEX-TRADE/bytex.git
cd bytex
dotnet build
dotnet run --project examples/Bytex.Examples -- backtest-ema-cross
```

The default branch tracks development. For a reproducible build of a
published release, check out its tag before building, for example
`git checkout v1.0.1` for Engine 1.0.1.

## Packages

Check [GitHub Releases](https://github.com/BYTEX-TRADE/bytex/releases)
for release artifacts and [NuGet.org](https://www.nuget.org/packages?q=Bytex)
for registry availability. The examples below use **1.0.1** throughout.
If your feed does not carry that version, build from source or use a
local feed with the matching release packages.

### Install from NuGet.org

In a directory containing a .NET 10 project, add the libraries your
strategy needs. For example, to write a backtest with technical indicators,
run these commands.

```bash
dotnet add package Bytex.Backtest --version 1.0.1
dotnet add package Bytex.Indicators --version 1.0.1
```

### Install from a local feed

Download all the `.nupkg` files for the same version from GitHub Releases
into an empty directory such as `./bytex-packages`. Keep NuGet.org enabled
for third-party dependencies. Run these commands in a new project directory
with no existing NuGet configuration. If the project already has a
`NuGet.Config` file, skip the first command and use its actual filename
in the second command.

```bash
dotnet new nugetconfig
dotnet nuget add source ./bytex-packages --name bytex-local --configfile ./nuget.config
dotnet add package Bytex.Backtest --version 1.0.1
dotnet add package Bytex.Indicators --version 1.0.1
```

Keep the directory available for future restores. The companion `.snupkg`
files contain debugging symbols and are optional for installation.

### Library packages

| Library | Purpose |
|---|---|
| `Bytex.Core` | Engine types, orders, risk and the strategy SDK |
| `Bytex.Indicators` | Technical indicators |
| `Bytex.Documents` | Validation and execution of strategy documents |
| `Bytex.Backtest` | Historical simulation and performance reports |
| `Bytex.Data` | Market archives, Parquet data and CSV loaders |
| `Bytex.Live` | Trading nodes and sandbox execution |
| `Bytex.Persistence.Postgres` | PostgreSQL state storage |
| `Bytex.Persistence.Redis` | Redis state storage and message streams |
| `Bytex.Persistence.S3` | S3-compatible archive storage |
| `Bytex.Adapters.Binance` | [Binance](../integrations/binance.md) |
| `Bytex.Adapters.Bitget` | [Bitget](../integrations/bitget.md) |
| `Bytex.Adapters.Bybit` | [Bybit](../integrations/bybit.md) |
| `Bytex.Adapters.Gate` | [Gate](../integrations/gate.md) |
| `Bytex.Adapters.Hyperliquid` | [Hyperliquid](../integrations/hyperliquid.md) |
| `Bytex.Adapters.Kraken` | [Kraken](../integrations/kraken.md) |
| `Bytex.Adapters.Kucoin` | [KuCoin](../integrations/kucoin.md) |
| `Bytex.Adapters.Okx` | [OKX](../integrations/okx.md) |
| `Bytex.Adapters.Databento` | [Databento](../integrations/databento.md) historical data |
| `Bytex.Adapters.Tardis` | [Tardis](../integrations/tardis.md) historical data |

## Command-line tool

Install `Bytex.Cli` as a .NET tool using the configured feeds.

```bash
dotnet tool install --global Bytex.Cli --version 1.0.1
bytex version
bytex --help
```

For an existing global installation, use
`dotnet tool update --global Bytex.Cli --version 1.0.1`.
Check the version before running the [CLI examples](cli.md).

## Docker

```bash
docker build -t bytex .
docker run --rm bytex version
docker run --rm -v $(pwd)/data:/data bytex backtest --config /data/run.json
```

The image contains the CLI, the example strategies as a plugin, and the
example configurations under `/app/configs`.

## Credentials

The synthetic backtest above needs no credentials. Venue adapters remain
in beta. Review the [integration guide](../integrations/README.md) for your
venue and account mode before enabling authenticated operations. Keep
credentials out of source control. The adapters accept the following
environment variables.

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
