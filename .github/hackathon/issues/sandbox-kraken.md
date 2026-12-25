# Add a Kraken sandbox configuration for public BTC/USD spot data

**Labels**  `good first issue` · `hackathon`

Run the existing EMA crossover strategy on live Kraken BTC/USD spot prices with local simulated execution. Submit the configuration and a short log from an actual run.

1. Add `examples/configs/sandbox-kraken-ema-cross.json` using the KuCoin starter as the template. Set `tradingRuntime.environment` to `sandbox` and the data factory to `KRAKEN`. Set `productType` to `spot` in the data client.
2. Load `bx-market:v2/KRAKEN/BTC-USD` through `instrumentProvider.loadIds`. Use the same `marketKey` in the strategy and set `candleSeries` to `bx-candle:v2/KRAKEN/BTC-USD/minute/1/last/computed`. These one-minute candles use public trades.
3. Set `SANDBOX` as the sole execution factory with venue `KRAKEN`. For the simulated cash account, suggested balances are `100000 USD` and `1 BTC`. The run uses public data and needs no exchange credentials.
4. Build `examples/Bytex.Examples` and place its `Bytex.Examples.dll` in `./plugins/`. From the repository root, run the command below. Include a short log from the run showing the market, Sandbox execution and evidence that the node received public market data. A positive data count in a node heartbeat, a live quote or candle, or a simulated fill consistent with the live feed can show this. A timestamped price and a fill are both optional. A more complete log helps the judges compare runs.

```sh
dotnet run --project src/Bytex.Cli -- --plugins ./plugins run --config examples/configs/sandbox-kraken-ema-cross.json
```

[Binance starter configuration](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/examples/configs/sandbox-binance-ema-cross.json) · [KuCoin starter configuration](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/examples/configs/sandbox-kucoin-ema-cross.json) · [Kraken adapter guide](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/docs/integrations/kraken.md) · [examples plugin](https://github.com/BYTEX-TRADE/bytex/blob/67b3e103043476a0490bb7afa146ec9ac339b116/examples/Bytex.Examples/ExamplesPlugin.cs)

Your pull request is your claim; no separate claim is needed. One exchange per person. The sandbox track offers six $20 places, one per exchange. Every submission that passes review and eligibility gets `bounty-accepted` and counts toward the Volume bonus; the strongest accepted configuration for each exchange gets its paid place, and on a tie the earlier one.
