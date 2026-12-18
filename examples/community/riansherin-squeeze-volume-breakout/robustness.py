#!/usr/bin/env python3
"""Robustness checks for the mirror backtest (still NOT the Bytex engine).

1. Per-year trade breakdown from the default-parameter run.
2. One-at-a-time parameter sensitivity around the defaults, to show the
   result is not a knife-edge fit. Defaults stay as in strategy.json;
   nothing here is used to re-tune the entry.
"""
import json
from collections import defaultdict

import mirror_backtest as mb


def summarise(result):
    return {
        "trades": result["trades"],
        "net_pnl_pct": result["net_pnl_pct"],
        "winrate_pct": result["winrate_pct"],
        "profit_factor": result["profit_factor"],
        "max_drawdown_pct": result["max_drawdown_pct"],
    }


def main():
    bars = mb.fetch_klines()
    base = mb.run(bars)

    by_year = defaultdict(lambda: {"trades": 0, "pnl_usdt": 0.0, "wins": 0})
    for t in base["trade_list"]:
        y = t["entry_time"][:4]
        by_year[y]["trades"] += 1
        by_year[y]["pnl_usdt"] = round(by_year[y]["pnl_usdt"] + t["pnl_usdt"], 2)
        by_year[y]["wins"] += 1 if t["pnl_usdt"] > 0 else 0

    grid = {
        "SQUEEZE_Z_MAX": [-0.3, -0.5, -0.8],
        "VOL_Z_MIN": [0.5, 1.0, 1.5],
        "SQUEEZE_HOLD_BARS": [3, 6, 10],
        "STOP_ATR": [1.5, 2.0, 2.5],
        "TARGET_R": [2.0, 3.0, 4.0],
        "TIME_STOP_BARS": [28, 42, 63],
    }
    sensitivity = {}
    for name, values in grid.items():
        original = getattr(mb, name)
        rows = []
        for v in values:
            setattr(mb, name, v)
            rows.append({"value": v, **summarise(mb.run(bars))})
        setattr(mb, name, original)
        sensitivity[name] = rows

    out = {
        "engine": "python-mirror robustness (NOT the Bytex engine result)",
        "bars": len(bars),
        "default": summarise(base),
        "by_entry_year": dict(sorted(by_year.items())),
        "sensitivity_one_at_a_time": sensitivity,
        "note": "Defaults are round values chosen before running; "
                "sensitivity is reported, not used to re-tune.",
    }
    with open("robustness.json", "w") as f:
        json.dump(out, f, indent=2)
    print(json.dumps(out, indent=2))


if __name__ == "__main__":
    main()
