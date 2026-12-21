# Community strategies

Contribute an original trading strategy that another developer can run and check. Open a pull request with one directory under `examples/community/<github-handle>-<strategy-name>/`. Use a short name such as `river-ema-pullback`. Changing only the parameters of an existing strategy does not qualify as an original entry.

The BYTEX team builds, validates and backtests every community strategy itself, JSON or C#. GitHub CI is not required for acceptance. You do not need to wait for workflow approval.

## What to submit

| File | What a reviewer needs |
| --- | --- |
| `README.md` | Explain the trading idea, market, candle timeframe or tick input, entry and exit conditions, position sizing and risk rules. Give the exact commands to run the strategy and reproduce the reported figures. |
| `strategy.json` or C# strategy source | For a JSON entry, use the Engine's version 2 strategy document format and name the file `strategy.json`. For C#, include the source, project and instructions for building and loading it. |
| `backtest.json` | Supply the runnable Engine backtest configuration. Identify the market data and time window, starting balances, fee and fill assumptions, parameter overrides and any seed used by the run. |
| `result.json` | Include the Engine's JSON result from that configuration. In your README, point to a few figures a reviewer can check, such as fills, final account value and maximum drawdown. State the currency and units. |

Use the [strategy document guide](../../docs/concepts/documents.md) and [document backtest configuration](../configs/backtest-document.json) for JSON entries. The [C# example strategy](../Bytex.Examples/Strategies/EmaCross.cs) shows how a compiled strategy fits into the Engine.

## Reproduce the run

Record the Engine commit or release and the exact input dataset. For generated data, give the generator command, seed and parameters. For archived data, give the source, period, acquisition command and a checksum or revision identifying the files used. If data access requires a subscription, state that in your README and explain how an eligible reviewer can obtain the same data. Share only data you have the right to redistribute.

From the repository root, replace the example directory name with your own. For a JSON entry, verify the document first.

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/river-ema-pullback/strategy.json
```

This runs the same document validator as CI. To check the document against the instruments and coverage in a local catalog, add `--catalog <catalog-directory>`. The document command checks structure and validation rules. The backtest produces the evidence for the strategy's results.

Prepare the catalog as described in your submission. Set `payload.documentPath` in the configuration to your submitted strategy document when using JSON. Keep paths relative to the documented working directory. Then run the configuration.

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/river-ema-pullback/backtest.json --output ./reports
```

For C#, add the global option `--plugins <built-plugin-directory>` before `backtest` and give the build command in your README. The Engine writes `reports/<run-id>/result.json`. Submit the result from that run and check that rerunning it reproduces the figures in your README. [CLI reference](../../docs/getting-started/cli.md) · [Contribution rules](../../CONTRIBUTING.md)
