#!/usr/bin/env python3
"""Replays the whole strategy from the plain CSVs alone, then compares with the engine's fills and equity.

usage: resimulate.py <run dir> --csv DIR [--csv DIR]

The simulation reads only the run's config.json and the CSVs (several --csv folders are joined: the OOS run needs
csv_is, for the 2023 warm-up, and csv_oos). The engine's output is read afterwards, by compare() alone.
Match = identical fill list (time, asset, leg, side, quantity, price, commission), and final equity and every 00:00
equity within 1e-6. Limits: forced closes follow the engine's bar rule (resim_venue.forced_price); no order is ever denied here.
The equity and Grossman-Zhou arithmetic is rounded like .NET System.Decimal (resim_venue.net); the Grossman-Zhou
ratio is then rounded half-even to 12 places (SPEC item 18). The peak uses bar volume (item 17).
Independence is limited: the rules follow SPEC_CARRY, but the C# was read to resolve the points marked "SPEC?".
"""
import argparse, pathlib, sys
from decimal import Decimal, getcontext

sys.dont_write_bytecode = True
getcontext().prec = 28  # as close to .NET decimal as the standard library gets

from audit_io import Data, Run, coin_of, iso, read_json, secs, window_of
from resim_strategy import Strategy
from resim_venue import Exchange

TOLERANCE = Decimal("0.000001")


def simulate(config, data_folders):
    payload = config["strategies"][0]["payload"]
    perps = {a["perp"] for a in payload["assets"]}
    funding_settled = any(s.get("marketKey") in perps for s in config["data"])
    coins = [a["name"] for a in payload["assets"]]
    spot_venue = payload["assets"][0]["spot"].split("/")[-2]
    perp_venue = payload["assets"][0]["perp"].split("/")[-2]
    venues = {v["venue"]: (v["accountType"], Decimal(v["startingBalances"][0].split()[0])) for v in config["venues"]}
    venues.setdefault("BRIDGE", ("cash", Decimal(0)))
    fees = {leg: Decimal(str(payload[leg + "TakerFee"])) for leg in ("spot", "perp")}
    for v in config["venues"]:
        leg = {spot_venue: "spot", perp_venue: "perp"}.get(v["venue"])
        if leg and "fees" in v:
            fees[leg] = Decimal(str(v["fees"]["taker"]))
    leverage = next(Decimal(v["defaultLeverage"]) for v in config["venues"] if v["accountType"] == "margin")
    exchange = Exchange([(c, spot_venue, perp_venue) for c in coins], venues, fees, leverage, funding_settled)
    start, end = (secs(payload[k]) if payload.get(k) else None for k in ("tradingStart", "flattenAt"))
    strategy = Strategy(payload, coins, exchange, spot_venue, perp_venue, start, end)
    data = Data(data_folders, coins, *window_of(config))
    keys = [(c, leg) for c in coins for leg in ("spot", "perp")]
    bar_times = set().union(*(data.bars[k] for k in keys))
    funding_times = set().union(*(data.funding[c] for c in coins))
    last = max(bar_times)  # the T+1s dispatch of the last stamp is past the end of the data and never runs
    for t in sorted(bar_times | funding_times):
        exchange.transfers(t)
        for key in keys:
            bar = data.bars[key].get(t)
            if bar:
                exchange.bar(t, key, bar)
                strategy.on_bar(t, key[0], key[1], bar)
        for c in coins:
            rate = data.funding[c].get(t)
            if rate is not None:
                exchange.funding(t, c, rate)
                strategy.on_funding(t, c, rate)
        if t in bar_times and t < last:
            exchange.transfers(t + 1)
            strategy.dispatch(t)
    return exchange, strategy


def compare(run, exchange, strategy):
    """The only place where engine output is read."""
    mine = sorted(exchange.fills)
    theirs = []
    for f in run.fills:
        coin, leg = coin_of(f["market"])
        theirs.append((f["t"], coin, leg, f["side"], f["qty"], f["px"], f["commission"]))
    theirs.sort()
    first = next((i for i, (a, b) in enumerate(zip(mine, theirs)) if a != b), None)
    if first is None and len(mine) != len(theirs):
        first = min(len(mine), len(theirs))
    currency = next(c for c in run.result["currencies"] if c["currency"] == "USDT")
    final = sum(exchange.balance.values(), Decimal(0)) + sum(
        (exchange.unrealized(k) for k, p in exchange.positions.items() if p.qty), Decimal(0))
    gap = abs(final - Decimal(currency["endingBalance"]))
    logged = {secs(r["time"]): Decimal(r["equity"]) for r in run.risk}
    ours = dict(strategy.daily_equity)
    both = logged.keys() & ours.keys()
    daily_gap = max((abs(ours[t] - logged[t]) for t in both), default=Decimal(0))
    ok = first is None and gap <= TOLERANCE and daily_gap <= TOLERANCE and logged.keys() == ours.keys()
    print(f"{run.run_id}: {'MATCH' if ok else 'MISMATCH'} fills {len(mine)}/{len(theirs)}, final equity {final:.8f}, "
          f"gap {gap:.8f}, daily equities {len(ours)}/{len(logged)} max gap {daily_gap:.8f}, "
          f"liquidation closes {len(exchange.liquidations)}, expired {exchange.expired}")
    if first is not None:
        show = lambda f: None if f is None else (iso(f[0]), *f[1:4], *(str(v) for v in f[4:]))
        print(f"  first differing fill #{first}: resim {show(mine[first] if first < len(mine) else None)} "
              f"engine {show(theirs[first] if first < len(theirs) else None)}")
    if daily_gap > TOLERANCE:
        t = min(t for t in both if abs(ours[t] - logged[t]) > TOLERANCE)
        print(f"  first differing day {iso(t)}: resim {ours[t]} engine {logged[t]}")
    return ok


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("run")
    p.add_argument("--csv", action="append", required=True)
    a = p.parse_args()
    config = read_json(pathlib.Path(a.run) / "config.json")
    exchange, strategy = simulate(config, a.csv)
    run = Run(a.run)  # engine output is loaded only now, after the simulation
    return 0 if compare(run, exchange, strategy) else 1


if __name__ == "__main__":
    sys.exit(main())
