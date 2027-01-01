# Hyperliquid BTC perpetual · sandbox run

2027-01-01 UTC, Debian 13 x64, .NET 10.0.405, Bytex 3019939dab7045b6fc9102ba1a93f1e6407f760e.
From the repo root with an empty plugins directory, run the following on Linux.

```sh
dotnet build examples/Bytex.Examples
dotnet build src/Bytex.Cli
mkdir -p plugins
cp examples/Bytex.Examples/bin/Debug/net10.0/Bytex.Examples.dll plugins/
timeout -s INT -k 20 390 dotnet src/Bytex.Cli/bin/Debug/net10.0/bytex.dll --plugins ./plugins run --config examples/configs/sandbox-hyperliquid-ema-cross.json
```

The timeout requests shutdown after 390 seconds (exit 124 is expected for a timeout).
Check for a live WebSocket, BTC-PERP book request, local margin account and increasing data counts.
The counts are cumulative data events, not the number of minute candles.
The strategy needs three bars to warm up. Market direction determines whether a paper order follows.

This run reached 631 data events, with no logged fills. Selected console lines follow.

```text
11:45:02.713 info: Bytex.Core.Engines.MarketDataService[0] Registered data client HYPERLIQUID
11:45:02.935 info: Bytex.Core.Engines.OrderCoordinator[0] Registered execution client HYPERLIQUID-SANDBOX for HYPERLIQUID
11:45:03.150 info: Bytex.Core.Trading.ModuleHost[0] Registered strategy EmaCross-001
11:45:03.152 info: Bytex.Live.TradingNode[0] Starting trading node SANDBOX-001 (Sandbox)
11:45:12.517 info: Bytex.Adapters.Hyperliquid.HyperliquidDataClient[0] WebSocket connected to wss://api.hyperliquid.xyz/ws
11:45:12.561 info: Bytex.Core.Engines.MarketDataService[0] Data client HYPERLIQUID connected
11:45:12.709 info: Bytex.Live.Sandbox.SandboxExecutionClient[0] Asked HYPERLIQUID for the book of bx-market:v2/HYPERLIQUID/BTC-PERP: this node's paper venue matches against it
11:45:12.833 info: Bytex.Core.Portfolios.Portfolio[0] Initialized account MarginAccount(id=HYPERLIQUID-SANDBOX, type=Margin, base=None, balances=[100000.00000000 USDC])
11:45:12.844 info: Bytex.Core.Engines.OrderCoordinator[0] Execution client HYPERLIQUID-SANDBOX connected
11:45:12.853 info: Bytex.Core.TradingRuntime.TradingRuntime[0] Starting tradingRuntime SANDBOX-001 (Sandbox, instance 5d86c50cb0424ce9bf0725553b663c37)
11:45:13.117 info: Bytex.Core.TradingRuntime.TradingRuntime[0] TradingRuntime SANDBOX-001 running
11:45:13.131 info: Bytex.Live.TradingNode[0] Trading node SANDBOX-001 running with 1 strategies
11:45:28.160 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 56 processed, orders open 0, positions open 0, data 49, events 1
11:46:43.185 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 209 processed, orders open 0, positions open 0, data 196, events 1
11:47:58.121 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 315 processed, orders open 0, positions open 0, data 297, events 1
11:49:13.128 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 460 processed, orders open 0, positions open 0, data 437, events 1
11:50:28.204 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 603 processed, orders open 0, positions open 0, data 575, events 1
11:51:28.123 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 663 processed, orders open 0, positions open 0, data 631, events 1
11:51:30.520 info: Bytex.Live.TradingNode[0] Stopping trading node SANDBOX-001
```
