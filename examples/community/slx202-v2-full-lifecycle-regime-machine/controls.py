"""Reproduce an early cutoff, an early session exit and a tight account drawdown limit."""
import json
from decimal import Decimal as D
from pathlib import Path
import subprocess
import sys

if not __debug__:
    raise RuntimeError("Run without -O so checks are enabled.")

HERE = Path(__file__).resolve().parent
OUT = Path(sys.argv[1])
OUT.mkdir(parents=True, exist_ok=True)
base = json.loads((HERE / "result.json").read_bytes(), parse_float=D)
cli = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll", "backtest"]


def replay(name, **settings):
    config = json.loads((HERE / "backtest.json").read_bytes())
    config["engine"]["runId"] = name
    if "drawdown" in settings:
        config["engine"]["tradingRuntime"]["orderPolicy"]["limits"]["maxDrawdown"] = settings["drawdown"]
    if "end" in settings:
        config["end"] = settings["end"]
    if "bars" in settings:
        config["strategies"][0]["payload"]["parameterOverrides"] = {"sessionBars": settings["bars"]}
    path = OUT / f"{name}.json"
    path.write_text(json.dumps(config), encoding="ascii")
    with (OUT / f"{name}.log").open("wb") as log:
        subprocess.run([*cli, "--config", path, "--output", OUT], stdout=log, stderr=subprocess.STDOUT, check=True)
    r = json.loads((OUT / name / "result.json").read_bytes(), parse_float=D)
    assert not r["faultedStrategies"] and not r.get("faultedModules")
    print(name, len(r["fills"]), "fills", r["trades"]["openPositions"], "open",
          r["currencies"][0]["totalPnl"], "USDT")
    return r


cut = 1735689600000000000
early = replay("first-year", end=cut)
assert early["fills"] == [x for x in base["fills"] if x["eventTime"] <= cut]
assert early["equityCurves"]["USDT"] == [x for x in base["equityCurves"]["USDT"] if x["timestamp"] <= cut]
session = replay("short-session", bars=60)
assert session["trades"]["openPositions"] == 0 and len(session["fills"]) == 2
assert session["fills"][-1]["eventTime"] == 1704067200000000000 + 60 * 14400 * 10**9
stress = replay("tight-drawdown", drawdown="0.1%")
assert not stress["trades"]["openPositions"] and len(stress["fills"]) == 2
assert stress["fills"][-1]["eventTime"] == 1704960000000000000
assert any(o["status"] == "denied" for o in stress["orders"])
assert b"DRAWDOWN_LIMIT" in (OUT / "tight-drawdown.log").read_bytes()
print("Drawdown liquidation", stress["fills"][-1]["eventTime"], "later denials",
      sum(o["status"] == "denied" for o in stress["orders"]))
