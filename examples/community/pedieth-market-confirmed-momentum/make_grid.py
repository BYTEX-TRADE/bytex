#!/usr/bin/env python3
"""Write the parameter grid this README reports: lookback 14/28/56 x stop 2.5/3.5/5 ATR,
with and without the BTC filter, on the tuning period and the holdout (36 runs).

Usage: python3 make_grid.py > mcm-grid.json
"""
import copy, json, os, sys

base = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "backtest.json")))
runs = []
for lookback in (14, 28, 56):
    for mult in ("2.5", "3.5", "5"):
        for floor, label in (("0", "filter"), ("-100", "nofilter")):
            for period, (start, end) in {"tuning": (None, "2024-01-01T00:00:00Z"), "holdout": ("2024-01-01T00:00:00Z", None)}.items():
                run = copy.deepcopy(base)
                run["engine"]["runId"] = f"mcm-grid-L{lookback}-k{mult}-{label}-{period}"
                run["strategies"][0]["payload"]["parameterOverrides"] = {"lookback": lookback, "atrMult": mult, "btcFloor": floor}
                if start: run["start"] = start
                if end: run["end"] = end
                runs.append(run)
json.dump(runs, sys.stdout, indent=2)
