# Spread-gated breakout

A widening bid–ask spread can make a breakout expensive to enter even when the midpoint has barely moved. This example checks the top of book before it sends a limit order.

## Entry and exit

- The simulated market is `SIM/BTCUSDT` spot. The strategy builds a Donchian high from the last 12 completed one-minute candles. It evaluates entries on quote events using that completed-bar level.
- A long entry requires a positive bid, an uncrossed quote, and a midpoint above the Donchian high. The spread fraction is `(ask - bid) / midpoint`. The default ceiling is `0.002` (20 basis points).
- When the entry condition turns true while flat, the strategy submits a fill-or-kill buy limit at the current ask. The order targets 1,000 USDT and is capped at the smaller of 1,000 USDT and 10% of free quote balance. The limit caps the entry price.
- The exit node places a stop 0.8% below the fill price and closes positions still open after four bars.

## Fixtures and assumptions

The hand-authored fixture contains 34 candles and 14 top-of-book quotes from `2026-01-01T00:00:00Z` through `00:33:00Z`. It covers warm-up, a wide quote that tightens at the same midpoint, and a second wide quote whose breakout disappears. The inputs use fixed prices and timestamps. The instrument definition is stored as JSON in the .fixture file.

The backtest starts with 10,000 USDT. The instrument charges 10 basis points for maker and taker fills. The simulator uses available size, candle-close execution for bars, certain eligible limit fills, zero random slippage, and fill-model seed `23`. The control overrides `maxSpreadFraction` to `0.02` (200 basis points) to admit both wide quotes in this fixture.

| Input with LF line endings | SHA-256 |
| --- | --- |
| `fixture/instrument.fixture` | `452b71ade2177dc643ce988f853acf2e1d1f856968a41c30aad66083280f40d9` |
| `fixture/bars.csv` | `e6d8eb3b5fbbe7a2835d6ef3219fb53f793d54f6e46d1ef151a844f85ca1b976` |
| `fixture/quotes.csv` | `488dd10017f0f3c533780a616ab624874e906aedf5503ce257d9a90e53729969` |

## Reproduce

Run these PowerShell commands from the Bytex repository root with the .NET 10 SDK. The recorded run used SDK `10.0.405` and engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`.

```powershell
$entry = 'examples/community/succinateworld-ux-spread-gated-breakout'
$catalog = 'out/bytex-spread-gated-breakout/catalog'
$market = 'bx-market:v2/SIM/BTCUSDT'
$candles = 'bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider'
$cli = 'src/Bytex.Cli/bin/Release/net10.0/bytex.dll'

dotnet build src/Bytex.Cli --configuration Release
dotnet $cli catalog add-instrument --path $catalog --file "$entry/fixture/instrument.fixture"
dotnet $cli catalog import-csv --path $catalog --file "$entry/fixture/bars.csv" --kind bars --instrument $market --candle-series $candles
dotnet $cli catalog import-csv --path $catalog --file "$entry/fixture/quotes.csv" --kind quotes --instrument $market
dotnet $cli catalog check --path $catalog
dotnet $cli documents validate --document "$entry/strategy.json" --catalog $catalog
dotnet $cli backtest --config "$entry/backtest.json"
dotnet $cli backtest --config "$entry/backtest-control.json"
```

Import the fixture once per catalog. For repeat runs, use the last two commands. Document validation warns about the extra work required for quote-triggered evaluation. Both reports are written under `out/bytex-spread-gated-breakout/reports/`.

## Recorded results

| Metric | 20 bp spread limit | 200 bp control |
| --- | ---: | ---: |
| First buy time (UTC) | 00:20:20 | 00:20:05 |
| First buy price (USDT per BTC) | 50,110.00 | 50,280.00 |
| Fills | 2 | 4 |
| Closed positions | 1 | 2 |
| Final account value (USDT) | 9,997.80131050 | 9,982.76031310 |
| Fees (USDT) | 1.99918950 | 3.98378690 |
| Maximum drawdown (USDT) | 2.19868950 | 17.23968690 |

The midpoint was 50,100 USDT at both first-entry times. The spread fell from 71.86 to 3.99 basis points in 15 seconds. At `00:27:05`, the guarded strategy skipped the second wide quote. The control bought at 50,580 USDT and its stop filled at 50,090 USDT ten seconds later.

Both runs ended below their starting balance. This synthetic comparison demonstrates the entry decision and simulated execution costs on the supplied event sequence. The engine-generated guarded report is [result.json](result.json). A second run produced byte-identical fill, position, and account CSVs for each configuration.

AI coding assistance was used. The strategy and fixtures were authored for this contribution and exercised through the Bytex CLI.
