#!/usr/bin/env python3
"""Funding-inclusive figures from an engine result.json.

The engine charges funding to the account (endingBalance and the funding table include it), but at this engine
commit its totalPnl, returnPercent, maxDrawdown and equity curve leave funding out (upstream issue #64). For a
strategy whose point is funding that matters, so this adds the result's own funding rows back onto its own equity
curve. It reads nothing but the result file.

usage: python3 funding-adjusted.py reports/<run-id>/result.json [...]
"""
import json
import sys
from decimal import Decimal


def figures(path):
    with open(path, encoding="utf-8") as f:
        r = json.load(f)
    c = next(x for x in r["currencies"] if x["currency"] == "USDT")
    start = Decimal(str(c["startingBalance"]))
    funding = sorted(((int(x["timestamp"]), Decimal(str(x["amount"]))) for x in r["funding"]), key=lambda x: x[0])
    curve = sorted(((int(p["timestamp"]), Decimal(str(p["equity"]))) for p in r["equityCurves"]["USDT"]), key=lambda x: x[0])
    peak, max_dd, max_dd_pct, paid, i = start, Decimal(0), Decimal(0), Decimal(0), 0
    for ts, equity in curve:
        while i < len(funding) and funding[i][0] <= ts:
            paid += funding[i][1]
            i += 1
        e = equity + paid
        peak = max(peak, e)
        if peak - e > max_dd:
            max_dd = peak - e
        if peak > 0 and (peak - e) / peak > max_dd_pct:
            max_dd_pct = (peak - e) / peak
    total_funding = sum((a for _, a in funding), Decimal(0))
    final = Decimal(str(c["endingBalance"])) + Decimal(str(c["unrealizedPnl"]))
    t = r["trades"]
    span = int(r["backtestEnd"]) - int(r["backtestStart"])
    held = 0
    for p in r["positions"]:
        opened = p.get("tsOpened")
        closed = p.get("tsClosed") or r["backtestEnd"]
        if opened:
            held += int(closed) - int(opened)
    q = Decimal("0.01")
    return {
        "run": r["runId"],
        "startUSDT": str(start),
        "finalEquityUSDT": str(final.quantize(q)),
        "netPnlUSDT": str((final - start).quantize(q)),
        "returnPct": str(((final - start) / start * 100).quantize(q)),
        "maxDrawdownPct": str((max_dd_pct * 100).quantize(q)),
        "maxDrawdownUSDT": str(max_dd.quantize(q)),
        "fundingUSDT": str(total_funding.quantize(q)),
        "commissionsUSDT": str(Decimal(str(c["totalCommissions"])).quantize(q)),
        "closedPositions": t["closedPositions"],
        "openPositions": t["openPositions"],
        "winners": t["winners"],
        "losers": t["losers"],
        "timeInMarketPct": str((Decimal(held) / Decimal(span) * 100).quantize(q)) if span else "0",
        "curveEndPlusFundingUSDT": str((curve[-1][1] + total_funding).quantize(q)) if curve else None,
    }


if __name__ == "__main__":
    for arg in sys.argv[1:]:
        print(json.dumps(figures(arg)))
