# Mentions and sentiment in a strategy document

A plugin with one node type, `assetfeed.daily`. It gives a strategy document two daily series for an asset from the [AssetFeed API](https://assetfeed.com/market-data/api?utm_source=github&utm_medium=pr&utm_campaign=integrations&utm_content=bytex): how often it was mentioned, and the sentiment index from 0 (very bearish) to 100 (very bullish).

It needs an AssetFeed API key.

## Download the data

The run never calls the API. You download a file first, so a backtest of the same file gives the same result.

```bash
export ASSETFEED_API_KEY=your-key
dotnet run --project examples/Bytex.Examples.AssetFeed -- download crypto bitcoin assetfeed-bitcoin.json
```

The arguments are the asset class (`crypto`, `stock`, `etf`, `forex` or `commodity`), the identifier (`bitcoin`, `AAPL`, `EUR-USD`) and the file to write. The command asks for the last 7 days. A fourth argument asks for more, if your key allows it (3, 7, 14, 30, 90, 180 or 365). The data arrives with a delay, and the newest day can be the day before yesterday. A new download replaces the file. When the API refuses a request, the command prints its explanation and writes nothing.

## Use it

```bash
dotnet build examples/Bytex.Examples.AssetFeed
dotnet run --project src/Bytex.Cli -- --plugins examples/Bytex.Examples.AssetFeed/bin/Debug/net10.0 documents validate --document examples/Bytex.Examples.AssetFeed/Documents/mood-above.json
```

[mood-above.json](Documents/mood-above.json) buys hourly BTCUSDT bars while the sentiment is above a level. To backtest it, point the `documentPath` of a backtest config at it, pass the same `--plugins` option, and use bars that cover the days in your file. The path in the node's `file` parameter starts at the working directory. It is an example of the wiring and not a trading signal.

## What a bar sees

A bar dated T (UTC) reads day T-2. A live node would not have that day's count any earlier, so the backtest does not get it earlier either. `lagDays` changes this, with a minimum of 1.

When the file has no value for the day, the output is empty and a condition that reads it is false. That includes days outside the file and days with too few posts to give a sentiment. The file is read when the strategy starts, so restart a running node after a new download.
