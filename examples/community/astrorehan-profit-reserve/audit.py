"""Check every trade and closing mark, then write a small table and the primary trade ledger."""
import csv
import json
from decimal import Decimal as D
from extended import cases
from reference import EX, ATOM, START, interval, simulate, stamp, votes


def read(path):
    report = json.loads(path.read_text(), parse_float=D)
    for name in ("runStarted", "runFinished", "elapsedSeconds"):
        del report[name]
    return report


def verify(case, spec):
    folder = EX / "obj" / case / "profit-reserve"
    report = read(folder / "result.json")
    if case in ("sample", "repeat"):
        assert report == read(EX / "result.json")
    params = spec["strategies"][0]["payload"]
    coin = params["series"].split("/")[2][:-4]
    times, rows = interval(coin, stamp(spec["start"]), stamp(spec["end"]))
    result = simulate(times, rows, votes(times, rows), int(params["fraction"] * 100), params["delayHours"],
                      step=D(".00001" if coin == "BTC" else ".0001"), rate=D(".003" if case.startswith("stress") else ".001"),
                      rule=params["rule"], detail=True)
    cash, draw, fees, fills, marks = result
    assert not report["faultedStrategies"] and not report["participation"]["boundedFills"]
    assert report["totalOrders"] == len(report["fills"]) == len(fills), (case, len(report["fills"]), len(fills))
    for expected, item in zip(fills, report["fills"]):
        actual = (item["eventTime"] // 10**6, item["side"], D(item["lastQty"]),
                  D(item["lastPx"]), D(item["commission"].split()[0]))
        assert actual == expected, (case, expected, actual)
        assert item["eventTime"] == expected[0] * 10**6
    curve = report["equityCurves"]["USDT"]
    assert len(curve) == len(times) == report["iterations"]
    for i, mark in enumerate(curve):
        assert mark["timestamp"] == times[i] * 10**6
        assert abs(mark["equity"] - marks[i]) <= ATOM, (case, i, mark, marks[i])
    quote = next(c for c in report["currencies"] if c["currency"] == "USDT")
    assert cash == quote["endingBalance"] and fees == quote["totalCommissions"]
    assert all(c["endingBalance"] == 0 for c in report["currencies"] if c is not quote)
    assert abs(draw - quote["maxDrawdownPercent"]) < D(".000001"), (case, draw, quote["maxDrawdownPercent"])
    if case in ("btc", "btc60"):
        (EX / "obj" / (case + "-fills.csv")).write_bytes((folder / "fills.csv").read_bytes())
    return [case, len(times), len(fills), f"{cash:.8f}", f"{(cash / START - 1) * 100:.6f}",
            f"{draw:.6f}", f"{fees:.8f}"]


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Assertions must be enabled")
    with (EX / "obj/engine.csv").open("w", newline="") as out:
        writer = csv.writer(out, lineterminator="\n")
        writer.writerow(["case", "hours", "fills", "ending_usdt", "return_pct", "max_dd_pct", "fees_usdt"])
        for case, spec in cases():
            row = verify(case, spec)
            writer.writerow(row)
            print(*row, flush=True)
