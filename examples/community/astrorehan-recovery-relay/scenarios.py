"""One fresh cash account per case. The annual sample is also the first later year."""
import json
from pathlib import Path

EX = Path(__file__).resolve().parent.relative_to(Path.cwd())
CASES = ["sample", "repeat", "reverse", "full", "depth", "first", "second", "reverseTie",
         "fees", "delay", "early", "later", "later-depth", "later-first", "later-second",
         "transfer", "transfer-depth", "transfer-first", "transfer-second",
         "fraction55", "fraction65", "window84", "window140", "budget50", "budget150"]
CASES += [str(year) for year in range(2018, 2027) if year != 2023]


def configuration(case):
    doc = json.loads((EX / "backtest.json").read_text())
    p = doc["strategies"][0]["payload"]
    if case in ("sample", "repeat", "reverse"):
        if case == "reverse":
            doc["data"].reverse()
        return doc
    start = int(case) if case.isdigit() else (2023 if case.startswith("later") else 2018)
    doc["start"] = f"{start}-01-01T00:00:01Z"
    stop = f"{start+1}-01-01T00:00:00Z" if case.isdigit() and start < 2026 else "2026-12-01T00:00:00Z"
    p["end"] = doc["end"] = "2023-01-01T00:00:00Z" if case == "early" else stop
    rule = case.split("-")[-1]
    if rule in ("depth", "first", "second", "reverseTie"):
        p["rule"] = rule
    if case.startswith("transfer"):
        doc["venues"][0]["startingBalances"] = ["10000 USDT"]
        for n, asset in enumerate(("BNB", "LTC")):
            p["series"][n] = doc["data"][n]["candleSeries"] = f"bx-candle:v2/BINANCE/{asset}USDT/hour/1/last/provider"
    if case == "fees":
        for feed in doc["data"]:
            feed["catalogPath"] = str(EX / "obj/cat30")
    if case == "delay":
        p["lagHours"] = 6
    for key in ("window", "budget", "fraction"):
        if case.startswith(key):
            value = int(case[len(key):])
            p[key] = value if key == "window" else value / 100
    return doc
