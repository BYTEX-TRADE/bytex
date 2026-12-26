# On live prices

The strategy has run in backtests, and for a few minutes on live prices with simulated fills. It has never traded real money.

## With simulated fills

A node of the Engine can run it on live prices. It needs no account and no key. Save this as `node.json`:

```json
{
  "tradingRuntime": { "moduleHostId": "SANDBOX-001", "environment": "sandbox" },
  "dataClients": [
    { "factory": "GATE", "clientId": "GATE", "config": { "productType": "Spot", "instrumentProvider": { "loadIds": ["bx-market:v2/GATE/ETH_USDT"] } } }
  ],
  "executionClients": [
    { "factory": "SANDBOX", "clientId": "GATE-SANDBOX", "config": { "venue": "GATE", "accountType": "cash", "startingBalances": ["95 ETH"] } }
  ],
  "strategies": [
    {
      "providerId": "bytex.importable", "name": "Floorkeeper.Strategies.Payroll.PayrollGuard",
      "payload": { "strategyId": "PayrollGuard-001", "bars": "bx-candle:v2/GATE/ETH_USDT/minute/1/last/provider", "wage": 10000, "months": 12 }
    }
  ],
  "store": { "directory": "./state" }
}
```

After step 2 of the [README](README.md), this runs it until you press Ctrl+C:

```
dotnet run --project src/Bytex.Cli -- --plugins ./plugins/floorkeeper-payroll run --config node.json
```

The account starts with coin, so the first check comes with the first candle, and the one after it at midnight UTC. On 25 December 2026 it went like this:

```
check 2026-12-25T22:07Z coin 95 cash 0.00 wages left 120000 cushion 1.2634 cash needed 93192.17: sell 58.3958 coin, buy 0 coin
check 2026-12-25T22:08Z coin 61.4423 cash 53519.96 wages left 120000 cushion 1.2631 cash needed 93222.32: sell 24.8773 coin, buy 0 coin
```

Gate's order book took 33.5577 ETH of the first sale, between 1597.67 and 1598.89 USDT, and the simulated venue cancelled the rest. So the strategy checked again a minute later. That sale was filled in full, between 1597.94 and 1599.06 USDT.

The node saves in the folder of `store` in which month the strategy began and when it last checked, and reads both back when it starts. The run above was stopped and started again, and did not sell a third time. To start it once more with this config, first delete `state/sandbox`, the folder of the simulated account.

## Before a real account

Nobody has done this yet. The list comes from the source of the Engine, release 1.0.1, and from runs with the simulated account.

- **Use the spot market of Binance.** On Gate and Bitget the strategy would sell and never buy back: the spot clients of the Engine for these two refuse a market purchase that is sized in coin. OKX refuses every order, unless the `payload` says `"useHyphensInClientOrderIds": false`.
- **Give it an account of its own,** and leave `openingShare` out. It takes all of the coin and all of the USDT there for the treasury.
- **Start the node again every day shortly before 00:00 UTC,** with a `store` in its config. Only a start reads the account. After that the node hears of changes, and can miss one when the connection breaks. A start also ends two states in which nothing is sold: the strategy waits for an order whose answer got lost, or an error has stopped it while the node runs on (`handler threw` in the log).
- **Never let the Engine close its position.** Leave `closePositionsOnStop` out of the config, and use neither `flatten` nor `--on-loss-limit flatten`. The Engine books the sale of coin that was there before the start as a short position. To close it, it buys the coin back with the money for the wages, as it did with the simulated account. For the same reason `--max-loss` takes a rise of the coin for a loss.
- **Take each wage out yourself** on the last day of the month, after the check at 00:00 UTC and its sale. If you take it earlier, the strategy sells coin for up to about twice the wage. If it is still there at 00:00 UTC on the first, the strategy takes it for paid, and can spend it on coin.
- **Keep the file that says when the year began,** `state/PayrollGuard-001.json` in the folder of `store`. While it is there, leave `months` as it is. If it is lost, set `months` to the number of wages left. Otherwise the strategy counts all twelve once more, and in the middle of the year it can sell all of the coin at once. Delete the file before a new year: after the last payday the strategy does nothing more.
- **Mind the size of a sale.** It goes out all at once, at the market and without a lowest price, so in a thin order book it can fill far below the last close. A sale larger than the venue takes in one order is refused, and the strategy does not split it.
