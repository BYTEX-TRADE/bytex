# Exchange sandbox track: Bitget — XIAOD

The repo ships sandbox configs for Binance and KuCoin only. This adds
Bitget spot (`examples/configs/sandbox-bitget-ema-cross.json`), mirroring
the KuCoin config's shape: public Bitget market data in, simulated
execution (`SANDBOX` factory) against the live book, no API keys.

- Factory name `BITGET`, instrument `bx-market:v2/BITGET/BTCUSDT`,
  candle series `bx-candle:v2/BITGET/BTCUSDT/minute/1/last/computed`
  (computed from trades, same choice as both shipped sandbox configs).
- Simulated balances 100,000 USDT + 1 BTC, EmaCross 5/13, trade size
  0.01 — identical strategy parameters to the Binance/KuCoin configs so
  the three sandboxes are directly comparable.
- Bitget's spot family needs no `productType` selector for spot (the
  selector distinguishes the futures families; see
  `docs/integrations/bitget.md`). If the run log shows the data client
  asking for one, add `"productType": "SPOT"` to the data client config
  and note it in the PR — that is the one field not verifiable from the
  docs alone.

## Live run done (2026-12-25) — log in `run-log.txt`

```sh
dotnet run --project src/Bytex.Cli -- --plugins <built-examples-dir> \
  run --config examples/configs/sandbox-bitget-ema-cross.json
```

Note the `--plugins` flag is required or startup fails resolving
`Bytex.Examples.Strategies.EmaCross`. Ran ~3.5 minutes on live prices
(engine commit `0cc833d`, .NET 10.0.405): public websocket connected
(`wss://ws.bitget.com/v2/ws/public`), SANDBOX execution client
registered for BITGET, account initialised at 100,000 USDT + 1 BTC,
EmaCross running, heartbeats at 1,335 / 2,644 / 4,102 processed events
with 0 open orders/positions (no crossover fill in the window), stopped
with SIGINT; shutdown lines began ("Stopping trading node") but the
process was killed by the harness timeout before printing the final
stopped line — stated as-is in the log. No `productType` field was
needed for spot. Full log: `run-log.txt` in this folder; paste it into
the PR body per `run-log-template.md`.
