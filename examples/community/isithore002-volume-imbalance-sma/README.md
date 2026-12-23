# Volume Imbalance Sampling SMA Crossover

This C# community strategy compares two ways of sampling a single synthetic BTC/USDT spot trade stream. Native volume-imbalance candles close when absolute cumulative aggressive buy volume minus aggressive sell volume reaches 5 BTC; each trade belongs to one candle and an incomplete final candle is excluded. Fixed-time candles close at one-minute boundaries. Activity changes the duration of imbalance bars, while the threshold and signal parameters are fixed. The experiment isolates the sampling choice and shows how the same crossover logic sees differing observations.

## Signal and risk rules

Both configurations use native computed Last-price candles and Bytex SMA(2)/SMA(3). After indicator initialization and a previous nonzero relationship, an upward cross buys .1 BTC at market only when the portfolio is flat and all cached strategy orders are terminal. A downward cross closes a long. Native reduce-only stop-market (4% below initial execution price) and limit target (10% above) protect the position; quantity follows actual position events, including amendments for incremental fills. A close cancels siblings. Unexpected protection failure halts entries and requests at most three reduce-only recovery attempts on distinct observed times. Actual orders and portfolio determine exposure. Stop price is a trigger, so adverse execution can exceed 4%.

## Reproduction

Use Bytex 1.0.1 at commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK 10.0.100, Python 3.11 or newer. Tested on Windows x64. From the engine repository root build the official CLI:

```powershell
dotnet build src/Bytex.Cli
```

Place this directory under `examples/community/isithore002-volume-imbalance-sma/` or use a separate local package folder. From that folder, run (replace the repository and fresh output paths with your own; output directory must not yet exist):

```powershell
python reproduce.py --repo <path-to-pinned-repo> --work <fresh-working-directory> --dotnet dotnet
python verify_results.py --work <same-working-directory>
```

For a portable SDK, replace the final `dotnet` argument with its executable path. The runner writes exact commands and logs in the working directory. It copies the source/configuration, builds the public importable C# plugin via `dotnet build Candidate.csproj -p:BytexBin=<built-CLI-directory> -p:NuGetAudit=false -p:RestoreSources=`, builds the generator with the equivalent property for `tools/TapeTools.csproj`, then runs `dotnet tools/bin/Debug/net10.0/TapeTools.dll generate`, `dotnet tools/bin/Debug/net10.0/TapeTools.dll probe` and `python verify_aggregation.py`. From the working directory it runs `dotnet <built-CLI-directory>/bytex.dll --plugins ./bin/Debug/net10.0 backtest --config A-1.json` and equivalents A-2, B-1, B-2. The runner prepares only output paths for each repeat. No account, credential or external market-data download is needed.

Dataset: 80 synthetic trades, ordered timestamps with explicit aggressor, 2025-01-01 00:00:00–00:14:20 UTC, generated in `tools/Program.cs` with seed 40721. Trade CSV SHA-256 with CRLF line endings is `14a8b5f62dc50750701c658b4058f0c419e9362c858260ff135c145402d9d4d5`. Independent decimal oracle compares native bars with the raw trades. Verifier compares both repeated engine reports and supplied results, excluding only runStarted, runFinished and elapsedSeconds; independently reconciles fees, balances, terminal orders and drawdown on shared trade marks.

## Matched benchmark

SIM cash spot, 1000 USDT and zero BTC, .1 BTC risk size, .1% maker/taker, zero configured latency, zero random slippage, fill seed 40721, `closePositionsAtEnd: true`. Both variants share every input except sampling and run identifiers. Main `result.json` and `benchmark/result.json` are engine outputs. Same bar-count lookbacks imply differing elapsed time.

| Metric | Fixed-time A | Imbalance B |
|---|---:|---:|
| Completed bars | 14 | 17 |
| Exposure seconds | 100 | 130 |
| Orders / fills / closed positions | 3/2/1 | 3/2/1 |
| Fees (USDT) | .021313 | .021214 |
| Final cash (USDT) | 1000.993687 | 1000.988786 |
| Net P&L (USDT) | .993687 | .988786 |
| Maximum drawdown (USDT, engine and shared marks) | .010149 | .010102 |

Both runs end flat. Synthetic data demonstrate controlled behavior and reproducibility. Backtest profit is not evidence of future profitability; the comparison does not establish general superiority over fixed-time aggregation.

## Known limitations

The supported example is zero-latency trade-only simulation with the supplied instrument and starting balances. With trade-only replay the engine fills market orders without book-size limits; independent depth fixtures exercised incremental entry, partial exits and rejected protection, but depth-constrained or delayed execution is outside the supported example. Small residual positions below minimum quantity or insufficient terminal liquidity can prevent flattening. The engine's explicit close-at-end contract fails if residual positions remain; the strategy logs unresolved long inventory and does not claim liquidation from a submitted request. The pinned engine has delayed-shutdown limitations: two 5-second-latency fixtures failed closing, and a third returned an initialized pending order. Candidate-specific cancel/modify rejection, cancel/fill races and concurrent entry fills during already-submitted exit are unverified. This example is not certified for live trading, recovery after restart, short positions or general execution safety.

AI assistance was used for development, verification and documentation.
