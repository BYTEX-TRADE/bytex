# Hyperliquid BTC-PERP Sandbox & Verified Engine Run Report

- **Engine:** BYTEX `1.0.1` (commit `0cc833d`)
- **Operating System:** Microsoft Windows 11 Home Single Language (`10.0.26300`, Build `26300`)
- **.NET SDK:** `10.0.405` (runtime `.NET 10.0.16`)
- **Sandbox Configuration:** [sandbox-hyperliquid-ema-cross.json](sandbox-hyperliquid-ema-cross.json)

---

## 1. Live Hyperliquid BTC-PERP Sandbox Verification

### Reproduction Commands (PowerShell / Bash)

```powershell
# 1. Build examples assembly and copy ONLY Bytex.Examples.dll into ./plugins
#    (avoids duplicate bytex.binance registration from copied adapter DLLs)
dotnet build examples/Bytex.Examples/Bytex.Examples.csproj -c Debug
New-Item -ItemType Directory -Force -Path ./plugins | Out-Null
Copy-Item examples/Bytex.Examples/bin/Debug/net10.0/Bytex.Examples.dll ./plugins/ -Force

# 2. Launch live Hyperliquid BTC-PERP sandbox node (no credentials required)
dotnet run --project src/Bytex.Cli -- --plugins ./plugins run `
  --config examples/configs/sandbox-hyperliquid-ema-cross.json
```

### Captured Live Run Log (70-Second Public Feed Session, Zero Errors)

```text
14:51:57.163 info: Bytex.Core.Engines.MarketDataService[0] Registered data client HYPERLIQUID
14:51:57.321 info: Bytex.Core.Engines.OrderCoordinator[0] Registered execution client HYPERLIQUID-SANDBOX for HYPERLIQUID
14:51:57.557 info: Bytex.Core.Trading.ModuleHost[0] Registered strategy EmaCross-HL-001
14:51:57.558 info: Bytex.Live.TradingNode[0] Starting trading node SANDBOX-HL-001 (Sandbox)
14:51:58.208 info: Bytex.Adapters.Hyperliquid.HyperliquidDataClient[0] WebSocket connected to wss://api.hyperliquid.xyz/ws
14:51:58.213 info: Bytex.Core.Engines.MarketDataService[0] Data client HYPERLIQUID connected
14:51:58.249 info: Bytex.Live.Sandbox.SandboxExecutionClient[0] Asked HYPERLIQUID for the book of bx-market:v2/HYPERLIQUID/BTC-PERP: this node's paper venue matches against it
14:51:58.280 info: Bytex.Core.Portfolios.Portfolio[0] Initialized account MarginAccount(id=HYPERLIQUID-SANDBOX, type=Margin, base=None, balances=[100000.00000000 USDC])
14:51:58.301 info: Bytex.Core.Engines.OrderCoordinator[0] Execution client HYPERLIQUID-SANDBOX connected
14:51:58.302 info: Bytex.Core.TradingRuntime.TradingRuntime[0] Starting tradingRuntime SANDBOX-HL-001 (Sandbox, instance fafd98ab20a64da9815d277d6ae93813)
14:51:58.341 info: Bytex.Core.TradingRuntime.TradingRuntime[0] TradingRuntime SANDBOX-HL-001 running
14:51:58.343 info: Bytex.Live.TradingNode[0] Trading node SANDBOX-HL-001 running with 1 strategies
14:52:28.360 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 290 processed, orders open 0, positions open 0, data 282, events 1
14:52:58.351 info: Bytex.Live.TradingNode[0] Heartbeat: queue 0 pending / 451 processed, orders open 0, positions open 0, data 442, events 1
```

---

## 2. Quick-Start EMA Cross Backtest (`backtest-ema-cross`)

Command: `dotnet run --project examples/Bytex.Examples -- backtest-ema-cross`

- **Build:** Passed (`0 Warning(s)`, `0 Error(s)`)
- **Period:** `2025-01-01T00:01:00.0000000Z -> 2025-01-04T11:20:00.0000000Z`
- **Iterations:** `5,000` bars processed in `2.012s` (`~2,485 bars/sec`)
- **Execution:** `178` orders, `86` closed positions (`0` open), `22.1%` win rate (`19` winners, `67` losers), avg duration `00:35:41.86`
- **USDT Account:** start `1,000,000.00` -> end `997,033.61810062` (`pnl -2,966.38189938 / -0.30%`, fees `4,544.11309143`, max drawdown `3,103.47734354 / 0.31%`, Sharpe `-12.98`, Sortino `-11.02`, profit factor `0.48`)
- **BTC Account:** start `10.00` -> end `10.00` (`0.00%`)

---

## 3. Live Public Venue Check (`BYTEX_LIVE_VENUE_TESTS=1`)

Command:
```powershell
$env:BYTEX_LIVE_VENUE_TESTS = '1'
dotnet test tests/Bytex.Adapters.Tests/Bytex.Adapters.Tests.csproj --filter "FullyQualifiedName~Live" --verbosity normal
```

- **Summary:** **70 Passed / 2 Failed / 0 Skipped** (`72` total, duration `7.09 min`, `0` compiler warnings)
- **Passed Venues (100% pass):**
  - `HYPERLIQUID` (instruments, derivative margin requirements, leverage ceiling, candle shape, window boundary — all passed in `188–363 ms`)
  - `BINANCE` (`spot`, `usdm`, `coinm`)
  - `BYBIT` (`spot`, `linear`, `inverse`)
  - `OKX` (`spot`, `swap`)
  - `KRAKEN` (`spot`, `futures`)
  - `BITGET` (`spot`, `usdt`)
  - `KUCOIN` (`spot`, `futures`)
  - `GATE` (`spot` + `gate-futures` instrument/leverage checks)
- **Failed Cases (2/72 — Local Host Socket Permission Block):**
  - `LiveHistoryShapeTests.A_candle_still_has_the_shape_the_recordings_assert(family: "gate-futures")`
  - `LiveHistoryShapeTests.The_last_bar_of_a_window_is_the_one_that_opens_at_its_end(family: "gate-futures")`
  - Error: `System.Net.Http.HttpRequestException: An attempt was made to access a socket in a way forbidden by its access permissions. (fx-api.gateio.ws:443)` (`SocketException` from local Windows firewall/ISP block on `fx-api.gateio.ws:443`; `api.gateio.ws` passed cleanly).
