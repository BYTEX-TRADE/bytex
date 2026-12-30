# Newsit

A post-announcement BTC trading strategy for the BYTEX Community track.

## Trading idea

Newsit tests whether a sharp negative market reaction to a scheduled economic announcement continues after the initial volatility. It uses completed price candles and public release timestamps to decide whether to open a short position.

The strategy uses hourly BTC-USD perpetual candles for the signal and one-minute candles for execution. It does not enter on every announcement.

## Strategy rules

| Parameter | Value |
| --- | --- |
| Market | BTC-USD perpetual (SIM) |
| Signal timeframe | 1 hour |
| Execution timeframe | 1 minute |
| Starting balance | 10,000 USD |
| Target position size | 750 USD |
| Leverage | 1× |
| Holding period | 24 hours |
| Maximum open positions | 1 |
| Maximum volume participation | 10% |
| Commission | 0.075% per fill |
| Fill-model seed | 42 |

**Entry:** Wait one full hour after the first hourly boundary at or after publication. Measure the price change from the last completed hourly close at or before release, normalized by the previous 24 hourly returns' standard deviation and the observation duration. A negative standardized return of at least 0.5 qualifies. Require 168 hours of contiguous pre-anchor history. Submit a simulated market sell one hour and one minute after the decision, only if the exact minute candle is available and its volume is sufficient.

**Position sizing:** Divide 750 USD by the decision close and round down to 0.001 BTC. Skip overlapping signals and entries without sufficient liquidity.

**Exit:** Close the position 24 hours after entry. Allow up to 15 minutes for a sufficiently liquid exit candle; an unresolved position fails verification.

**Execution:** BYTEX's native close-only fill model prices a sell at `(close + low) / 2` and a buy at `(close + high) / 2`. Funding is applied at its recorded timestamps. There is no guaranteed stop-loss. The strategy is backtest-only.

## Run the backtest

Requirements: Python 3.10+, Git and .NET 10 SDK (tested with 10.0.405).

Engine revision: [0cc833dadc17d5e616a2109f1c7f184541184ab8](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8).

```sh
git clone --branch community/newsit https://github.com/Agozie180/bytex.git
cd bytex
python3 examples/community/agozie180-newsit/scripts/judge.py all
```

On Windows, use `py -3` instead of `python3`. For a standalone Newsit checkout, follow [STANDALONE.md](STANDALONE.md).

### Build and prepare

From the BYTEX repository root:

```sh
dotnet build -m:1 -c Release examples/community/agozie180-newsit/Strategy/NewsitV3.csproj
python3 examples/community/agozie180-newsit/scripts/judge.py build
python3 examples/community/agozie180-newsit/scripts/fixture.py
python3 examples/community/agozie180-newsit/scripts/judge.py prepare
```

The build command places the C# strategy plugin in `.newsit-community/plugins`. Preparation generates and imports the synthetic dataset into the BYTEX catalog. It uses 529 hourly candles, 11 minute candles and 528 synthetic funding events from January 1–23, 2020 UTC. Prices alternate ±5 USD around 10,000 USD with seven constructed announcement scenarios; all input parameters and SHA-256 checksums are in [fixture.py](scripts/fixture.py) and [fixture-input.json](evidence/fixture-input.json). No external market data or API key is needed for this run.

```sh
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll --plugins .newsit-community/plugins backtest --config examples/community/agozie180-newsit/backtest.json --output .newsit-community/reports
python3 examples/community/agozie180-newsit/scripts/judge.py run
```

The verification command repeats the backtest twice and compares economic outputs with the submitted result.

## Backtest results

Generated-data fixture; monetary values in USD.

| Metric | Result |
| --- | ---: |
| Starting balance | 10,000.00 |
| Final account value | 10,004.61 |
| Net account change | +4.61 |
| Return | +0.0461% |
| Commissions | 3.35 |
| Maximum drawdown | 24.74 |
| Closed positions | 3 |
| Fills | 6 |
| Funding receipts | 72 |

The original run passed 14 signal checks and reproduced the same economic results twice. See [result.json](result.json) and [verification.txt](evidence/verification.txt). These synthetic results verify the implementation, not historical profitability.

### Historical results

The separate study used actual dYdX BTC perpetual market data and 129 scheduled Fed/BLS announcements. Net USD account changes, with a separate 10,000 USD starting balance per year:

| Year | Native engine, +1 minute | Doubled commission |
| --- | ---: | ---: |
| 2024 | +42.53 | +26.50 |
| 2025 | +34.72 | +23.20 |
| 2026 | −0.34 | −13.22 |

See [historical research and reproduction](research/README.md), [data manifests and methodology](research/) and [release timestamps](events-v2-provenance.json). The historical study has not established a dependable profitable edge.

## Submission files

- [C# strategy and project](Strategy/)
- [Backtest configuration](backtest.json)
- [Engine result](result.json)

Apache 2.0. AI-assisted implementation and research.
