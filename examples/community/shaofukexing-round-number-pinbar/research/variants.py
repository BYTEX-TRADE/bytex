#!/usr/bin/env python3
"""Builds the ablation documents and run plans used in the README.

Every variant is submitted-v1.json with one or more named changes. "final" is ../strategy.json itself.
Usage: variants.py <btc-1m.csv> <out-dir>
"""
import copy
import json
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
V1 = json.loads((HERE / "submitted-v1.json").read_text())
FINAL = json.loads((HERE.parent / "strategy.json").read_text())
CSV, OUT = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve()
OUT.mkdir(parents=True, exist_ok=True)


def node(doc, name):
    return next(n for n in doc["nodes"] if n["id"] == name)


def add(doc, name, kind, params=None):
    doc["nodes"].append({"id": name, "type": kind, **({"params": params} if params else {})})


def wire(doc, source, target):
    """Connects source to target, replacing whatever fed target before."""
    doc["edges"] = [e for e in doc["edges"] if e["to"] != target] + [{"from": source, "to": target}]


def drop(doc, *names):
    doc["nodes"] = [n for n in doc["nodes"] if n["id"] not in names]
    doc["edges"] = [e for e in doc["edges"] if not {e["from"].split(":")[0], e["to"].split(":")[0]} & set(names)]


def tidy(doc):
    used = json.dumps(doc["nodes"])
    doc["parameters"] = [p for p in doc["parameters"] if f'"$param": "{p["name"]}"' in used]


def setting(doc, name, value):
    next(p for p in doc["parameters"] if p["name"] == name)["value"] = str(value)


def no_latch(doc):
    doc.pop("phases", None)
    doc.pop("transitions", None)


def limit_entry(doc):
    node(doc, "buy")["params"].update(orderType="limit", postOnly=True, cancelAfterBars=5, offset={"unit": "atr", "value": "0.25"})
    wire(doc, "bars:close", "buy:price")
    wire(doc, "atrFast:value", "buy:atr")


def trend_1m(doc):
    add(doc, "trendEma", "ind.ema", {"period": 1000})
    add(doc, "aboveTrend", "cond.compare", {"op": "gt"})
    add(doc, "trendSlope", "ind.slope", {"lookback": 250})
    add(doc, "trendUp", "cond.compare", {"op": "gt", "value": "0"})
    add(doc, "regime", "cond.all")
    add(doc, "trendGate", "flow.gate")
    for source, target in (("bars:bars", "trendEma:bars"), ("bars:close", "aboveTrend:a"), ("trendEma:value", "aboveTrend:b"),
                           ("trendEma:value", "trendSlope:value"), ("trendSlope:value", "trendUp:a"), ("aboveTrend:out", "regime:a"),
                           ("trendUp:out", "regime:b"), ("setup:out", "trendGate:in"), ("regime:out", "trendGate:enable"), ("trendGate:out", "gate:in")):
        wire(doc, source, target)


def sweep(doc):
    drop(doc, "zoneWidth", "zoneTop")
    wire(doc, "round:below", "nearRound:b")


def two_hour(doc):
    doc["candleSeriesDefinitions"][0].update(step=2, aggregation="hour", source="computed")


def cooldown_60(doc):
    setting(doc, "cooldownBars", 60)


def no_trend(doc):
    drop(doc, "trendEma", "aboveTrend", "trendSlope", "trendUp", "regime", "trendGate")
    wire(doc, "setup:out", "gate:in")


def no_sweep(doc):
    """Back to v1's proximity zone: the low only has to come within one ATR of the level."""
    add(doc, "zoneWidth", "ind.math", {"op": "multiply", "value": "1"})
    add(doc, "zoneTop", "ind.math", {"op": "add"})
    for source, target in (("atrFast:value", "zoneWidth:a"), ("round:below", "zoneTop:a"), ("zoneWidth:value", "zoneTop:b"), ("zoneTop:value", "sweptRound:b")):
        wire(doc, source, target)


def v1_exit(doc):
    node(doc, "protect")["params"].update(target={"unit": "r", "value": "2.5"}, trail={"enabled": True, "afterR": "1.5", "to": "breakeven", "value": "0"})


def shifted_grid(offset):
    def change(doc):
        add(doc, "shifted", "ind.math", {"op": "add", "value": str(offset)})
        add(doc, "level", "ind.math", {"op": "subtract", "value": str(offset)})
        for e in doc["edges"]:
            if e["from"] == "round:below":
                e["from"] = "level:value"
        for source, target in (("bars:close", "shifted:a"), ("shifted:value", "round:price"), ("round:below", "level:a")):
            wire(doc, source, target)
    return change


def variant(name, base, *changes):
    doc = copy.deepcopy(base)
    for change in changes:
        change(doc)
    tidy(doc)
    path = OUT / f"{name}.json"
    path.write_text(json.dumps(doc, indent=2))
    return {"name": name, "document": str(path)}


def plan(name, variants, data):
    (OUT / f"plan-{name}.json").write_text(json.dumps({"variants": variants, "data": data}, indent=1))


ladder = [
    variant("v1", V1),
    variant("v1-nolatch", V1, no_latch),
    variant("v1+limit", V1, no_latch, limit_entry),
    variant("v1+trend", V1, no_latch, trend_1m),
    variant("v1+sweep", V1, no_latch, sweep),
    variant("v1+2h", V1, no_latch, two_hour),
    variant("v1+cooldown60", V1, no_latch, cooldown_60),
    variant("final", FINAL),
    variant("final-trend", FINAL, no_trend),
    variant("final-sweep", FINAL, no_sweep),
    variant("final-trail", FINAL, v1_exit),
    variant("final+limit", FINAL, limit_entry),
]
edges = ["2022-01-01", "2022-07-01", "2023-01-01", "2023-07-01", "2024-01-01", "2024-07-01", "2025-01-01", "2025-07-01", "2026-01-01", "2026-07-01", "2026-12-01"]
halves = [f"csv:{CSV}:{a}:{b}" for a, b in zip(edges, edges[1:])]
plan("real-dev", ladder, halves[:5])
plan("real-holdout", ladder, halves[5:])
plan("real-full", ladder, [f"csv:{CSV}"])
plan("synthetic-14d", ladder[:8], ["up:7"] + [f"{k}:{s}" for k in ("up", "zero", "down") for s in range(301, 321)])
plan("synthetic-139d", ladder, [f"{k}:{s}:200000" for k in ("0.498", "0.5", "0.502", "regime") for s in range(201, 211)])
plan("placebo-grid", [variant(f"grid{o:03}", FINAL, shifted_grid(o)) for o in range(0, 500, 25)], halves)
