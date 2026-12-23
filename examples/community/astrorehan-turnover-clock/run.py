"""Run from the repository root after building the plugin and both catalogs."""
import json
from pathlib import Path
import subprocess
import sys

EX = Path(__file__).resolve().parent.relative_to(Path.cwd())
CLI = Path("src/Bytex.Cli/bin/Release/net10.0/bytex")
CASES = ("base", "repeat", "trend", "opposite", "shift", "hold", "stress", "lag2",
         "early", "early-trend", "ETH", "ETH-trend", "LTC", "LTC-trend", "XRP", "XRP-trend",
         "hour", "hour-trend", "hour-stress", "hour-hold")


def config(name):
    doc = json.loads((EX / "backtest.json").read_text())
    data = doc["data"][0]
    payload = doc["strategies"][0]["payload"]
    if name.startswith("hour"):
        doc["start"] = "2023-11-30T01:00:00Z"
        payload["series"] = data["candleSeries"] = data["candleSeries"].replace("/day/", "/hour/")
    if name.endswith("stress"):
        data["catalogPath"] = str(EX / "obj/market30")
    if name == "lag2":
        payload["lag"] = 2
    if name.startswith("early"):
        doc["start"] = "2020-01-02T00:00:00Z"
        payload["firstSignal"] = "2020-02-01T00:00:00Z"
        payload["liquidateAt"] = doc["end"] = "2024-01-01T00:00:00Z"
    if name[:3] in ("ETH", "LTC", "XRP"):
        payload["series"] = data["candleSeries"] = data["candleSeries"].replace("BTC", name[:3])
    if name in ("opposite", "shift", "hold"):
        payload["rule"] = name
    if name == "hour-hold":
        payload["rule"] = "hold"
    if name.endswith("trend"):
        payload["rule"] = "trend"
    return doc


if __name__ == "__main__":
    for name in sys.argv[1:] or CASES:
        if name not in CASES:
            raise ValueError(name)
        path = EX / "backtest.json"
        if name not in ("base", "repeat"):
            path = EX / "obj" / (name + ".json")
            path.write_text(json.dumps(config(name), indent=2) + "\n")
        subprocess.run([CLI, "--plugins", EX / "bin/Release/net10.0", "backtest",
                        "--config", path, "--output", EX / "obj" / name], check=True)
