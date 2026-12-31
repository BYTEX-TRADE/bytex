"""Replays with one change at a time. All configurations and extra quote tapes stay outside the example."""
import hashlib
import json
import subprocess
import sys
from decimal import Decimal as D
from pathlib import Path

HERE = Path(__file__).resolve().parent
PLUGIN, OUT = map(Path, sys.argv[1:])
OUT.mkdir(parents=True, exist_ok=True)
cli = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll"]
instrument, = Path("catalog/instruments").glob("*.json")


def run(name, seed=None, **changes):
    cfg = json.loads((HERE / "backtest.json").read_bytes())
    cfg["engine"]["runId"] = name
    cfg["strategies"][0]["payload"].update(changes)
    path = OUT / f"{name}.json"
    with (OUT / f"{name}.log").open("wb") as log:
        def call(cmd):
            subprocess.run(cmd, stdout=log, stderr=subprocess.STDOUT, check=True)

        if seed is not None:
            tape = OUT / name / "data"
            call([sys.executable, HERE / "generate.py", tape, "--seed", str(seed), "--count", "3600"])
            print(seed, hashlib.sha256((tape / "quotes.csv").read_bytes()).hexdigest())
            catalog = tape / "catalog"
            if catalog.exists():
                raise ValueError("Use an empty controls path for each set of runs.")
            call([*cli, "catalog", "add-instrument", "--path", catalog, "--file", instrument])
            call([*cli, "catalog", "import-csv", "--kind", "quotes", "--instrument", cfg["data"][0]["marketKey"],
                  "--file", tape / "quotes.csv", "--path", catalog, "--timestamp-format", "unix_ms"])
            cfg["data"][0]["catalogPath"] = str(catalog.resolve())
        path.write_text(json.dumps(cfg), encoding="ascii")
        call([*cli, "--plugins", PLUGIN, "backtest", "--config", path, "--output", OUT])

    r = json.loads((OUT / name / "result.json").read_bytes(), parse_float=D)
    if r["faultedStrategies"] or r.get("faultedModules") or r["trades"]["openPositions"] or r["liquidations"]:
        raise RuntimeError(name)
    u = r["currencies"][0]
    peak = max(D(p["peakQuantity"]) for p in r["positions"])
    if peak > D(str(cfg["strategies"][0]["payload"]["inventoryLimit"])):
        raise RuntimeError("Position limit breached")
    if name == "tight-stop":
        end = r["fills"][-1]["eventTime"]
        if end >= cfg["strategies"][0]["payload"]["stopQuotingAt"] or any(o["tsLast"] > end for o in r["orders"]):
            raise RuntimeError("Expected early stop and no re-entry")
        print("Stopped at", end, "last order", r["orders"][-1]["type"])
    print(name, len(r["fills"]), "fills", "peak ETH", peak, "P&L", u["totalPnl"], "drawdown", u["maxDrawdown"])


run("midpoint", micropriceWeight=0)
run("no-skew", gamma=0)
run("tight-stock", inventoryLimit=0.2)
run("tight-stop", maxDrawdownUsdt=2)
for extra in range(1032026, 1032030):
    run(f"seed-{extra}", seed=extra)
