#!/usr/bin/env python3
"""Materialises the runnable configs of the study from ../backtest.json and ../configs/falsification-runs.json.

usage: make_runs.py <is|oos> [--out DIR] [--catalog DIR] [--allow-oos]

Writes DIR/configs/<runId>.json for the six runs plus determinism-1 and determinism-2 (two replays of run 01).
DIR defaults to out/gianni04-segregated-carry-cvar/<window>; run the CLI with `--output DIR`.
All paths in the configs are relative to the repository root, which must be the working directory.
"""
import argparse, copy, json, pathlib, re, sys
from decimal import Decimal

ROOT = pathlib.Path(__file__).resolve().parent.parent
WINDOWS = {
    "is": {"catalog": "data/carry/catalog_is", "tradingStart": "", "flattenAt": "2023-12-31T21:00:00Z"},
    "oos": {"catalog": "data/carry/catalog_oos_warm", "tradingStart": "2024-01-01T00:00:00Z",
            "flattenAt": "2026-12-28T21:00:00Z"},
}


def load(path):
    """JSON with numbers kept as written."""
    return json.loads(pathlib.Path(path).read_text(encoding="utf-8"), parse_float=Decimal)


def dumps(value):
    text = json.dumps(value, indent=2, default=lambda d: "#dec#" + format(d, "f"))
    return re.sub(r'"#dec#(-?[0-9.]+)"', r"\1", text) + "\n"


def unify(config):
    """One cross-margined venue UNI: spot and perp re-keyed, fees carried by the UNI instruments, no transfers."""
    payload = config["strategies"][0]["payload"]
    renamed = {}
    for asset in payload["assets"]:
        spot = f"bx-market:v2/UNI/{asset['name']}USDT"
        perp = f"bx-market:v2/UNI/{asset['name']}USDT-PERP"
        renamed.update({asset["spot"]: spot, asset["perp"]: perp})
        asset.update(spot=spot, perp=perp, signal=spot)
    for source in config["data"]:
        if source["dataKind"] == "bars":
            old = source["candleSeries"].replace("bx-candle:", "bx-market:").removesuffix("/hour/1/last/provider")
            source["candleSeries"] = renamed[old].replace("bx-market:", "bx-candle:") + "/hour/1/last/provider"
        else:
            source["marketKey"] = renamed[source["marketKey"]]
    perp_venue = next(v for v in config["venues"] if v["venue"] == "BINANCEPERP")
    venue = {k: v for k, v in perp_venue.items() if k != "fees"}
    capital = sum(Decimal(v["startingBalances"][0].split()[0]) for v in config["venues"])
    venue.update(venue="UNI", startingBalances=[f"{capital.normalize():f} USDT"])
    config["venues"] = [venue]
    payload["unified"] = True


def materialise(baseline, overrides, run_id, window, catalog, out):
    config = copy.deepcopy(baseline)
    payload = config["strategies"][0]["payload"]
    config["engine"]["runId"] = run_id
    payload["channel"] = run_id
    payload.update(tradingStart=window["tradingStart"], flattenAt=window["flattenAt"],
                   riskLogPath=f"{out}/{run_id}/risk_log.csv", eventLogPath=f"{out}/{run_id}/event_log.csv")
    for venue in config["venues"]:
        for module in venue.get("modules", []):
            module["parameters"]["channel"] = run_id
    for source in config["data"]:
        source["catalogPath"] = catalog
    unknown = set(overrides) - {"payload", "venueFees", "unifiedMargin", "dropPerpFunding"}
    if unknown:
        sys.exit(f"unknown override {sorted(unknown)}")
    for key, value in overrides.get("payload", {}).items():
        if key not in payload:
            sys.exit(f"override of unknown payload member {key}")
        payload[key] = value
    for venue in config["venues"]:
        fee = overrides.get("venueFees", {}).get(venue["venue"])
        if fee is not None:
            venue["fees"].update(maker=fee, taker=fee)
    if overrides.get("dropPerpFunding"):
        perps = {a["perp"] for a in payload["assets"]}
        config["data"] = [s for s in config["data"] if s.get("marketKey") not in perps]
    if overrides.get("unifiedMargin"):
        unify(config)
    return config


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("window", choices=WINDOWS)
    p.add_argument("--out")
    p.add_argument("--catalog")
    p.add_argument("--allow-oos", action="store_true", help="required for the Out-of-Sample window")
    a = p.parse_args()
    if a.window == "oos" and not a.allow_oos:
        sys.exit("refused: the OOS window needs --allow-oos (only after the parameters are frozen)")
    window = WINDOWS[a.window]
    catalog = a.catalog or window["catalog"]
    out = a.out or f"out/gianni04-segregated-carry-cvar/{a.window}"
    baseline = load(ROOT / "backtest.json")
    runs = load(ROOT / "configs" / "falsification-runs.json")["runs"]
    jobs = [(r["id"], r["overrides"]) for r in runs] + [("determinism-1", {}), ("determinism-2", {})]
    folder = pathlib.Path(out) / "configs"
    folder.mkdir(parents=True, exist_ok=True)
    for run_id, overrides in jobs:
        config = materialise(baseline, overrides, run_id, window, catalog, out)
        (folder / f"{run_id}.json").write_text(dumps(config), encoding="utf-8", newline="\n")
        print((folder / f"{run_id}.json").as_posix())


if __name__ == "__main__":
    main()
