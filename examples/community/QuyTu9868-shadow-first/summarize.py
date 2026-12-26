"""Prints the README figures from the reports. Run after backtest.json and compare.json."""
import json
import math
import pathlib
import statistics

REPORTS = pathlib.Path(__file__).resolve().parents[3] / "data" / "shadow-first" / "reports"
RUNS = ["shadow-first-oos", "base-oos", "shadow-first-is", "base-is", "is-n1", "is-n2", "is-n4", "is-n5",
        "nohalt-shadow-first-oos", "nohalt-base-oos", "nohalt-shadow-first-is", "nohalt-base-is"]


def load(name):
    return json.loads((REPORTS / name / "result.json").read_text())


def net_returns(name):
    """Net return in percent of each position, 0.1% fee on both sides, keyed by open time."""
    return {p["tsOpened"]: 100 * (p["avgPxClose"] * 0.999 - p["avgPxOpen"] * 1.001) / p["avgPxOpen"]
            for p in load(name)["positions"] if p.get("avgPxClose")}


print(f"{'run':26}{'return %':>10}{'max DD %':>10}{'trades':>8}{'PF':>6}{'fees USDT':>11}{'denied':>8}")
for name in RUNS:
    report = load(name)
    usdt = next(c for c in report["currencies"] if c["currency"] == "USDT")
    denied = sum(1 for order in report["orders"] if order["status"] == "denied")
    print(f"{name:26}{usdt['returnPercent']:10.2f}{usdt['maxDrawdownPercent']:10.2f}"
          f"{report['trades']['closedPositions']:8}{usdt['profitFactor']:6.2f}{usdt['totalCommissions']:11.0f}{denied:8}")

print("\nSignals the filter took against signals it skipped (runs without the drawdown stop), net % per trade")
for period in ("oos", "is"):
    base = net_returns("nohalt-base-" + period)
    filtered = net_returns("nohalt-shadow-first-" + period)
    taken = [value for key, value in base.items() if key in filtered]
    skipped = [value for key, value in base.items() if key not in filtered]
    difference = statistics.mean(taken) - statistics.mean(skipped)
    error = math.sqrt(statistics.variance(taken) / len(taken) + statistics.variance(skipped) / len(skipped))
    print(f"{period}: taken {statistics.mean(taken):+.3f} ({len(taken)}), skipped {statistics.mean(skipped):+.3f} "
          f"({len(skipped)}), difference {difference:+.3f}, t {difference / error:.2f}")
