# Run report: same 178 orders, two versions, different fill prices

Ubuntu 22.04.5 LTS (x86_64 container, 1 vCPU, 1 GB RAM), .NET SDK 10.0.405, `BYTEX-TRADE/bytex` at `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d` (release 1.0.1) and `a0e400c3438e29dd0839bca6b081491c097606b2` (0.11.0).


**Operating system and version**

Ubuntu 22.04.5 LTS, x86_64, container.

**.NET SDK version**

10.0.405

**Quick start and EMA backtest**

Clean clone of `BYTEX-TRADE/bytex`, `dotnet build` from the repository root: 0 warnings, 0 errors, 57 s. `dotnet run --project examples/Bytex.Examples -- backtest-ema-cross` ran to completion on both commits below.

**Live venue results**

Partial. Binance spot returns HTTP 451, "Service unavailable from a restricted location", so the Binance instrument test fails before it can compare anything. The rest of the suite did not finish inside the 115 s window I gave it twice; it was still running when I stopped it. No other venue reported a failure in the output I captured. Treat the venue column as untested rather than passing.

**Live venue test log**

```
[xUnit.net] Bytex.Adapters.Tests.Live.LiveInstrumentShapeTests.What_a_venue_lists_still_has_the_fields_the_recordings_assert(family: "binance-spot", venue: "BINANCE") [FAIL]
Bytex.Live.Network.VenueHttpException : GET /api/v3/exchangeInfo returned 451:
  "msg": "Service unavailable from a restricted location according to 'b. Eligibility' in https://www.binance.com/en/terms."
  at Bytex.Adapters.Binance.BinanceInstrumentProvider.LoadAllAsync(...)
```

**What worked, what broke, and what was unclear?**

Worked: clone, build, both backtests, no warnings. The EMA example is a good smoke test because it exercises sizing, fills and the report writer in under a second.

Broke: the fill price changed between the last pre-release commit and the 1.0.1 release commit, on an identical run.

| | 0.11.0 (`a0e400c`) | 1.0.1 (`1aa9c57`) |
| --- | --- | --- |
| Orders | 178 | 178 |
| Positions | 86 | 86 |
| Win rate | 22.1% | 22.1% |
| PnL | -2,000.33 USDT (-0.20%) | -2,966.38 USDT (-0.30%) |
| Fees | 4,544.20 USDT | 4,544.11 USDT |
| Max drawdown | 2,359.88 (0.24%) | 3,103.48 (0.31%) |
| Profit factor | 0.60 | 0.48 |
| Sharpe | -8.72 | -12.98 |

Same order ids, same timestamps, same quantities. The first fill alone:

```
0.11.0  OrderFilled(O-20250101-003000-001-001-1, Buy 0.285854 @ 50142.58, commission=14.33345706 USDT, Taker)
1.0.1   OrderFilled(O-20250101-003000-001-001-1, Buy 0.285854 @ 50146.08, commission=14.33445755 USDT, Taker)
```

and the second:

```
0.11.0  OrderFilled(O-20250101-010200-001-001-2, Sell 0.500000 @ 50169.48, commission=25.08474000 USDT, Taker)
1.0.1   OrderFilled(O-20250101-010200-001-001-2, Sell 0.500000 @ 50166.20, commission=25.08310000 USDT, Taker)
```

So the entry fills higher and the exit fills lower in 1.0.1, on the same bars. Fees barely move, so this is not a commission change. A 0.007% shift per fill compounds to a 966 USDT swing over 178 orders and turns a -0.20% run into a -0.30% one. Anyone comparing backtests across these two commits is comparing fill models, not strategies.

Unclear: which change between `a0e400c` and `1aa9c57` moved the simulated fill price. Nothing in the release notes mentions the simulated venue. I did not bisect the range, so I am not naming a commit. Two things worth checking: the slippage model on the simulated venue, and the reference price a market fill is taken against.

Each version is deterministic on its own. I ran 1.0.1 twice and got identical fills, and 0.11.0 twice with identical fills. The difference is only between versions.

**Did you use AI during this run?**

Yes.

**Your first ten minutes in Bytex Studio (optional)**

Did not try Studio. The CLI was enough to reproduce and compare the runs.
