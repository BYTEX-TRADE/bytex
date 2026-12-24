"""Replay every reference window that requested more than 10% of a bar in a single fill."""
import csv
from decimal import Decimal as D
import json
import subprocess
from scenarios import EX, configuration

obj = EX / "obj"
with (obj / "rolling.csv").open() as f:
    flagged = [r for r in csv.DictReader(f) if int(r["over_cap"])]
with (obj / "participation.csv").open("w", newline="") as f:
    out = csv.writer(f, lineterminator="\n")
    out.writerow(["start", "reference_cash", "engine_cash", "reference_dd", "engine_dd",
                  "orders", "fills", "bounded_fills", "bounded_quantity"])
    for r in flagged:
        key = "cap-" + r["start"]
        c = configuration("full")
        p = c["strategies"][0]["payload"]
        p.update(window=int(r["window"]), budget=int(r["budget"]), lagHours=int(r["lag"]))
        c["start"] = r["start"] + "T00:00:01Z"
        p["end"] = c["end"] = str(int(r["start"][:4]) + 2) + r["start"][4:] + "T00:00:00Z"
        path = obj / (key + ".json")
        path.write_text(json.dumps(c))
        with (obj / (key + ".log")).open("w") as log:
            subprocess.run(["src/Bytex.Cli/bin/Release/net10.0/bytex", "--plugins", EX / "bin/Release/net10.0",
                            "backtest", "--config", path, "--output", obj / key],
                           stdout=log, stderr=subprocess.STDOUT, check=True)
        report = json.loads((obj / key / "recovery-relay/result.json").read_text(), parse_float=D)
        quote = next(row for row in report["currencies"] if row["currency"] == "USDT")
        assert not report["faultedStrategies"]
        assert all(row["endingBalance"] == 0 for row in report["currencies"] if row is not quote)
        part = report["participation"]
        out.writerow([r["start"], r["end_usdt"], quote["endingBalance"], r["max_dd_pct"],
                      f"{quote['maxDrawdownPercent']:.8f}", report["totalOrders"], len(report["fills"]),
                      part["boundedFills"], part["boundedQuantity"]])
        print(key, flush=True)
