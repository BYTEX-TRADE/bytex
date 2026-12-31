"""Compare a result.json with the figures in this README.

python3 check_result.py [result.json]   exits 0 when every figure matches
"""
import json
import pathlib
import sys

EXPECTED = {
    "Orders": 193,
    "Closed positions": 89,
    "Winners": 34,
    "Commissions": 5754.57262179,
    "Total PnL": 50787.80935031,
    "Ending balance": 150787.80935031,
    "Maximum drawdown": 17986.66330679,
}

path = sys.argv[1] if len(sys.argv) > 1 else pathlib.Path(__file__).with_name("result.json")
result = json.loads(pathlib.Path(path).read_text(encoding="utf-8-sig"))
usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
actual = {
    "Orders": result["totalOrders"],
    "Closed positions": result["trades"]["closedPositions"],
    "Winners": result["trades"]["winners"],
    "Commissions": usdt["totalCommissions"],
    "Total PnL": usdt["totalPnl"],
    "Ending balance": usdt["endingBalance"],
    "Maximum drawdown": usdt["maxDrawdown"],
}

failed = 0
for name, want in EXPECTED.items():
    ok = abs(actual[name] - want) < 1e-6
    failed += not ok
    print(f"{'ok  ' if ok else 'DIFF'} {name}: {actual[name]:,}" + ("" if ok else f" (README: {want:,})"))
sys.exit(1 if failed else 0)
