#!/usr/bin/env python3
"""Local pre-submit gate for the Bytex community strategy entry.

This is NOT the engine's `documents validate` and cannot prove the engine
accepts the document. It catches, offline, the failures we can catch:
broken JSON references, unregistered/out-of-range $params, strategy <->
backtest config mismatches, and drift between strategy.json and the Python
reference simulator's default Params (the mirror claim in the README).
Exit 0 = all checks pass; exit 1 lists every failure.
"""
import json, sys
from pathlib import Path
from backtester import Params

HERE = Path(__file__).parent

def load(name):
    with open(HERE / name) as f:
        return json.load(f)

def check(strategy, backtest, params=Params()):
    errs = []
    def need(cond, msg):
        if not cond: errs.append(msg)

    nodes = strategy.get("nodes", [])
    ids = [n.get("id") for n in nodes]
    need(len(ids) == len(set(ids)), f"duplicate node ids: {ids}")
    idset = set(ids)
    by_id = {n["id"]: n for n in nodes}

    for e in strategy.get("edges", []):
        for side in ("from", "to"):
            node = str(e.get(side, "")).split(":")[0]
            need(node in idset, f"edge {e} references unknown node {node!r}")

    declared = {p["name"]: p for p in strategy.get("parameters", [])}
    need(len(declared) == len(strategy.get("parameters", [])), "duplicate parameter names")
    for name, p in declared.items():
        try:
            v, lo, hi, step = (float(p[k]) for k in ("value", "min", "max", "step"))
        except (KeyError, ValueError):
            errs.append(f"param {name}: value/min/max/step not numeric: {p}"); continue
        need(lo <= v <= hi, f"param {name}={v} outside [{lo},{hi}]")
        need(step > 0 and abs((v - lo) / step - round((v - lo) / step)) < 1e-9,
             f"param {name}={v} not on step {step} from min {lo}")

    def walk(x, path="$"):
        if isinstance(x, dict):
            if set(x) == {"$param"}:
                need(x["$param"] in declared, f"{path}: unregistered $param {x['$param']!r}")
            for k, v in x.items(): walk(v, f"{path}.{k}")
        elif isinstance(x, list):
            for i, v in enumerate(x): walk(v, f"{path}[{i}]")
    walk(strategy)

    for ph in strategy.get("phases", []):
        for nid in ph.get("nodes", []):
            need(nid in idset, f"phase {ph.get('id')} references unknown node {nid!r}")
    phase_ids = {ph.get("id") for ph in strategy.get("phases", [])}
    need(sum(1 for ph in strategy.get("phases", []) if ph.get("initial")) == 1,
         "exactly one initial phase required")
    for t in strategy.get("transitions", []):
        need(t.get("from") in phase_ids and t.get("to") in phase_ids,
             f"transition references unknown phase: {t}")
        need(str(t.get("on", "")).split(":")[0] in idset,
             f"transition trigger references unknown node: {t}")

    # --- mirror check: strategy.json values == simulator defaults ---
    def pval(name): return float(declared[name]["value"])
    mirror = [("emaFast", params.ema_fast), ("emaTrend", params.ema_trend),
              ("rsiCap", params.rsi_cap), ("lookback", params.range_lookback),
              ("bufferAtr", params.stop_buffer_atr), ("riskPct", params.risk_pct)]
    for name, sim in mirror:
        if name in declared:
            need(pval(name) == float(sim), f"mirror drift: {name}={pval(name)} vs simulator {sim}")
    need(pval("emaFast") < pval("emaTrend"), "emaFast must be < emaTrend at defaults")
    buy = by_id.get("buy", {}).get("params", {})
    need(buy.get("onlyWhenFlat") is True, "buy.onlyWhenFlat must be true (one position)")
    sizing = buy.get("sizing", {})
    need(sizing.get("mode") == "riskPercent", "sizing.mode must be riskPercent")
    if "maxPercentOfBalance" in sizing:
        need(float(sizing["maxPercentOfBalance"]) == params.max_notional_pct,
             "mirror drift: maxPercentOfBalance vs simulator cap")
    protect = by_id.get("protect", {}).get("params", {})
    need(float(protect.get("target", {}).get("value", -1)) == params.target_r,
         "mirror drift: target R vs simulator")
    need(protect.get("timeStopBars") == params.time_stop_bars,
         "mirror drift: timeStopBars vs simulator")
    trail = protect.get("trail", {})
    need(trail.get("enabled") is True and float(trail.get("afterR", -1)) == params.breakeven_after_r,
         "mirror drift: breakeven trail vs simulator")
    rng = by_id.get("range", {}).get("params", {})
    need(rng.get("excludeCurrent") is True, "range.excludeCurrent must be true (no self-referential stop)")

    # --- strategy <-> backtest config consistency ---
    series = strategy.get("candleSeriesDefinitions", [])
    need(len(series) == 1, "expected exactly one candleSeriesDefinition")
    markets = [i.get("marketKey", "") for i in strategy.get("instruments", [])]
    need(len(markets) == 1, "expected exactly one instrument")
    if series and markets:
        agg, step = series[0].get("aggregation"), series[0].get("step")
        tail = markets[0].split("/")[-2:]  # [venue, symbol]
        expect = f"bx-candle:v2/{tail[0]}/{tail[1]}/{agg}/{step}/last/provider"
        got = [d.get("candleSeries") for d in backtest.get("data", [])]
        need(got == [expect], f"backtest candleSeries {got} != strategy-derived {expect!r}")
        venues = [v.get("venue") for v in backtest.get("venues", [])]
        need(venues == [tail[0]], f"backtest venues {venues} != strategy venue {tail[0]!r}")
    paths = [s.get("payload", {}).get("documentPath", "") for s in backtest.get("strategies", [])]
    need(any(p.endswith("strategy.json") for p in paths),
         f"backtest documentPath does not point at strategy.json: {paths}")
    balances = [b for v in backtest.get("venues", []) for b in v.get("startingBalances", [])]
    need(balances == [f"{int(params.start_equity)} USDT"],
         f"startingBalances {balances} != simulator start {params.start_equity} USDT")
    return errs

def main():
    errs = check(load("strategy.json"), load("backtest.json"))
    if errs:
        print(f"FAIL ({len(errs)}):")
        for e in errs: print(" -", e)
        return 1
    print("PASS: references, $params, phases/transitions, simulator mirror, "
          "and strategy<->backtest consistency all check out locally.")
    print("NOTE: this is not the engine's `documents validate`; that still "
          "requires the engine run.")
    return 0

if __name__ == "__main__":
    sys.exit(main())
