"""Run the frozen config and a small set of independent controls from the repository root."""
import json
from pathlib import Path
import subprocess
import sys

EX = Path(__file__).resolve().parent.relative_to(Path.cwd())
CLI = Path("src/Bytex.Cli/bin/Release/net10.0/bytex")
BASE = EX / "backtest.json"


def run(key):
    config = json.loads(BASE.read_text())
    if key == "dev":
        config["start"] = "2020-01-02T00:00:00Z"
        config["end"] = "2024-01-01T00:00:00Z"
        for strategy in config["strategies"]:
            strategy["payload"]["firstSignal"] = "2020-04-01T00:00:00Z"
            strategy["payload"]["liquidateAt"] = config["end"]
    elif key == "ungated":
        config["strategies"][0]["payload"]["requiredPositive"] = 1
    elif key == "stress":
        for feed in config["data"]:
            feed["catalogPath"] = str(EX / "obj/cat50")
    elif key == "reverse":
        config["data"].reverse()
        config["strategies"].reverse()
    elif key not in ("test", "repeat"):
        raise ValueError(key)

    path = BASE
    if key != "test":
        config["engine"]["runId"] = "path-" + key
        path = EX / "obj" / (key + ".json")
        path.write_text(json.dumps(config, indent=2) + "\n")
    subprocess.run([CLI, "--plugins", EX / "bin/Release/net10.0",
                    "backtest", "--config", path, "--output", EX / "obj" / key], check=True)


for name in sys.argv[1:] or ["test", "repeat", "reverse", "dev", "stress", "ungated"]:
    run(name)
