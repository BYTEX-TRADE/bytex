# VWAP Mean Reversion (range regime only) — BYTEX strategy package

Long-only mean-reversion strategy for the [BYTEX](https://github.com/BYTEX-TRADE/bytex)
trading engine, plus its explainer page, gate-check tool and demo video. Built by
**agungvg** for the BYTEX hackathon on DoraHacks.

- Explainer / demo page: https://bytex-vwap-reversion.vercel.app
- Demo video (~2 min): [demo video](https://github.com/agungvg/bytex-vwap-reversion/blob/main/docs/demo.mp4)
- Strategy document: [strategy.json](strategy.json) ·
  backtest config: [backtest.json](backtest.json) ·
  engine report: [result.json](result.json)

> **Honest headline: the backtest loses −0.80%.** The data is the engine's seeded
> synthetic random walk, which has no mean to revert to, so a reversion strategy
> should lose to fees here — and it does (commissions are most of the loss). The run
> proves the document validates, sizes, stops and targets as described. It is not a
> performance claim and not investment advice.

## The strategy in 30 seconds

Buy a dip stretched below the daily VWAP **only** when the market is ranging:

| Condition (same 1-minute bar) | Default |
| --- | --- |
| Close below VWAP by more than `deviationPct` | 0.35% |
| ADX(14) below `adxMax` (ranging, not trending) | 25 |
| RSI(14) below `rsiMax` (oversold) | 35 |

All three → market buy, only when flat. Size is risk-based (`riskPct` 0.5% of
balance against the stop, capped at 25% of balance). The 0.35% stretch is deliberate:
the simulated instrument charges 0.10% maker and 0.10% taker, so a round trip costs
about 0.20% before slippage — a smaller stretch cannot pay its own fees even when
price reverts all the way to VWAP.

Exits: target = the VWAP at entry · stop = 1.5 × ATR(14) below the signal close ·
time stop = 120 bars. A reversion that never comes is closed, not hoped for.

The strategy is a BYTEX version-2 strategy document (JSON graph of typed nodes:
`ind.vwap`, `ind.adx`, `ind.rsi`, `ind.atr`, `ind.distance`, conditions, order
action, risk exit), so the same document runs in a backtest or a live node.

## Tracks entered

1. **Strategy** — `agungvg-vwap-reversion` community strategy document + backtest config.
2. **Run report** — engine backtest report from the submitted config:
   [result.json](result.json) (figures below).

## Backtest result (from `result.json`)

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (BYTEX-TRADE/bytex).
Document validation: **valid, 0 warnings**. Data: the repository's seeded synthetic
catalog (`TestData.RandomWalkBars`, seed 7, start price 50,000), 10,000 one-minute
bars, 2025-01-01T00:01Z to 2025-01-07T22:40Z, `SIM/BTCUSDT`, starting balance
100,000 USDT, default parameters (no overrides), 0.10% maker / 0.10% taker fees.

| Figure | Value |
| --- | ---: |
| Bars / iterations | 10,000 |
| Orders | 42 |
| Fills | 39 |
| Positions (closed / open) | 14 (14 / 0) |
| Win rate | 35.7% (5 winners, 9 losers) |
| Starting balance | 100,000.00 USDT |
| Final account value | 99,195.66 USDT |
| Realized P&L | −804.34 USDT (−0.80%) |
| Commissions | 696.80 USDT |
| Maximum drawdown | 998.28 USDT (1.00%) |
| Profit factor | 0.25 |

Why it loses, plainly: a random walk has no mean to revert to — a stretch below VWAP
carries no information about the next bars. The ADX gate keeps the strategy out of the
strongest trends (only 14 trades in 10,000 bars), but the trades it does take still pay
~0.20% round-trip fees against a target only 0.35% away, and commissions (696.80 USDT)
are most of the −804.34 USDT loss. On a real ranging market the same rules are the test.

## Reproduce the run

From the BYTEX repository root (.NET 10 SDK, see `global.json`), with this strategy at
`examples/community/agungvg-vwap-reversion/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/agungvg-vwap-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/agungvg-vwap-reversion/backtest.json \
  --output ./reports
```

No subscription or external data is needed; anyone can regenerate the exact input and
the figures above.

## Gate-check tool (CLI + MCP)

The entry gate as a small dependency-free Python tool — same thresholds and boundary
semantics as the strategy document (`stretch > 0.35`, `ADX < 25`, `RSI < 35`):

```sh
python3 tools/gate_check.py --stretch 0.42 --adx 18 --rsi 29
# [PASS] stretched ... [PASS] ranging ... [PASS] oversold ...
# BUY: All three hold -> market buy ...

python3 tools/gate_check.py --close 49800 --vwap 50000 --adx 31 --rsi 29 --json
python3 tools/mcp_server.py   # MCP stdio server, tool: check_vwap_reversion_gate
python3 -m unittest discover -s tools -v   # 12 tests
```

## What's in this package

| Path | What |
| --- | --- |
| `strategy.json` | BYTEX v2 strategy document |
| `backtest.json` | Pinned backtest config (100,000 USDT, defaults) |
| `result.json` | Engine run report — source of every figure above |
| `demo/index.html` | Static explainer page with gate simulator + real equity chart |
| `docs/demo.mp4` | ~2-minute demo video (English narration, burned-in captions) |
| `docs/demo.srt` / `docs/demo.vtt` | Caption files for the video |
| `tools/gate_check.py` | CLI gate check (stretch / ADX / RSI verdict) |
| `tools/mcp_server.py` | MCP stdio server exposing the same check |
| `tools/test_gate_check.py` | 12 unit tests (logic, CLI, MCP) |
| `assets/logo.png` / `logo.svg` | Coin-style logo (PNG 512×512) |
| `PITCH.md` · `SUBMISSION-DRAFT.md` · `DEMO-SCRIPT.md` | Pitch, form draft, video script |

## Honest limits

Mean reversion in a range is a known idea; the contribution is the regime gate and the
risk exits expressed as a checkable engine document, not a claim of alpha. One-minute
bars make fees and slippage decisive, and a backtest is only as honest as its fill
model. Simulated results do not predict live trading. Not investment advice.

## License

Apache-2.0 (see [`LICENSE`](LICENSE)), matching upstream BYTEX.
