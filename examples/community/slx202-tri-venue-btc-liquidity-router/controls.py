"""Run three controlled replays against the same catalog and check feed-order sensitivity."""
from decimal import Decimal as D
import json
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
PLUGIN, OUT = map(Path, sys.argv[1:])
OUT.mkdir(parents=True, exist_ok=True)
cli = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll", "--plugins", PLUGIN, "backtest"]
published = json.loads((HERE / "result.json").read_bytes(), parse_float=D)


def cash(run):
    return next(c for c in run["currencies"] if c["currency"] == "USDT")


for name in ("hold", "reverse", "through-only"):
    cfg = json.loads((HERE / "backtest.json").read_bytes())
    cfg["engine"]["runId"] = name
    if name == "hold":
        cfg["strategies"][0]["payload"]["enableRouting"] = False
    elif name == "reverse":
        cfg["data"].reverse()
    else:
        for venue in cfg["venues"]:
            venue["probFillOnLimit"] = 0
    path = OUT / f"{name}.json"
    path.write_text(json.dumps(cfg), encoding="ascii")
    with (OUT / f"{name}.log").open("wb") as log:
        subprocess.run([*cli, "--config", path, "--output", OUT], stdout=log, stderr=subprocess.STDOUT, check=True)
    r = json.loads((OUT / name / "result.json").read_bytes(), parse_float=D)
    if r["faultedStrategies"] or r.get("faultedModules") or r["trades"]["openPositions"]:
        raise RuntimeError(name)
    if name == "reverse":
        # The chronological ordering of simultaneous fills can vary.
        def sorted_fills(run):
            return sorted(run["fills"], key=lambda f: (f["eventTime"], f["clientOrderId"]))

        if sorted_fills(r) != sorted_fills(published) or r["equityCurves"] != published["equityCurves"]:
            raise ValueError("Changing feed order changed economics")
    u = cash(r)
    print(name, "fills", len(r["fills"]), "fees", u["totalCommissions"],
          "ending USDT", u["endingBalance"], "routing minus control", cash(published)["endingBalance"] - u["endingBalance"])
