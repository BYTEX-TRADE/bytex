"""Generate the entire predeclared engine matrix from one shipped configuration."""
import json
from pathlib import Path

EX = Path(__file__).resolve().parent.relative_to(Path.cwd())
CASES = ["sample", "repeat", "btc", "unreserved", "mix40", "hold40", "hold95",
         "stress", "lag6", "eth", "eth-open"] + [str(y) for y in range(2018, 2027) if y != 2020]


def configuration(case):
    c = json.loads((EX / "backtest.json").read_text())
    p = c["strategies"][0]["payload"]
    d = c["data"][0]
    if case in ("sample", "repeat"):
        return c
    year = int(case) if case.isdigit() else 2018
    c["start"] = f"{year}-01-01T00:00:01Z"
    p["end"] = c["end"] = (f"{year+1}-01-01T00:00:00Z" if case.isdigit() and year < 2026
                            else "2026-12-01T00:00:00Z")
    if case.startswith("eth"):
        p["series"] = d["candleSeries"] = p["series"].replace("BTC", "ETH")
    if case in ("unreserved", "eth-open"):
        p["fraction"] = 0
    if case in ("mix40", "hold40", "hold95"):
        p["rule"] = case
    if case == "stress":
        d["catalogPath"] = str(EX / "obj/cat30")
    if case == "lag6":
        p["delayHours"] = 6
    return c
