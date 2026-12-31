"""Rerun the other three combinations of band and slice count with the same data and costs."""
import json
from decimal import Decimal as D
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
PLUGIN, OUT = map(Path, sys.argv[1:])
OUT.mkdir(parents=True, exist_ok=True)
cli = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll", "--plugins", PLUGIN, "backtest"]


def metrics(path):
    run = json.loads(path.read_bytes(), parse_float=D)
    if run["faultedStrategies"] or run.get("faultedModules") or run["trades"]["openPositions"]:
        raise RuntimeError(f"Unusable run at {path}")
    u = next(c for c in run["currencies"] if c["currency"] == "USDT")
    gross = sum(D(f["lastQty"]) * D(f["lastPx"]) for f in run["fills"])
    print(run["runId"], len(run["fills"]), gross, u["totalCommissions"], u["endingBalance"],
          round(u["maxDrawdownPercent"], 6))
    return gross


print("run fills traded_USDT fees_USDT final_USDT max_drawdown_pct")
baseline = metrics(HERE / "result.json")
for slices, band in [(4, 0), (1, 0.0075), (1, 0)]:
    cfg = json.loads((HERE / "backtest.json").read_bytes())
    name = f"children-{slices}-band-{int(band * 10000)}bp"
    cfg["engine"]["runId"] = name
    cfg["strategies"][0]["payload"].update(slices=slices, band=band)
    path = OUT / f"{name}.json"
    path.write_text(json.dumps(cfg), encoding="ascii")
    with (OUT / f"{name}.log").open("wb") as log:
        subprocess.run([*cli, "--config", path, "--output", OUT],
                       stdout=log, stderr=subprocess.STDOUT, check=True)
    traded = metrics(OUT / name / "result.json")
    if slices == 4:
        print("Gross turnover reduction from band (%)", 100 * (1 - baseline / traded))
