"""Readers for one run directory and for the plain CSV data. Money is Decimal, time is integer UTC seconds."""
import csv, hashlib, json, pathlib
from datetime import datetime, timezone
from decimal import Decimal, ROUND_HALF_EVEN

E8 = Decimal("0.00000001")
HOUR, DAY = 3600, 86400


def money8(x):
    """The engine's Money rounding: 8 places, ties to even."""
    return x.quantize(E8, rounding=ROUND_HALF_EVEN)


def secs(text):
    return int(datetime.fromisoformat(text[:19]).replace(tzinfo=timezone.utc).timestamp())


def iso(t):
    return datetime.fromtimestamp(t, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def rows(path):
    path = pathlib.Path(path)
    if not path.exists() or path.stat().st_size == 0:
        return []
    with path.open(newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f))


def read_json(path):
    return json.loads(pathlib.Path(path).read_text(encoding="utf-8-sig"), parse_float=Decimal)


def coin_of(market_key):
    """('BTC', 'spot'|'perp') of a market key such as bx-market:v2/UNI/BTCUSDT-PERP."""
    venue, symbol = market_key.split("/")[-2:]
    perp = venue == "BINANCEPERP" or symbol.endswith("-PERP")
    return symbol.split("USDT")[0], "perp" if perp else "spot"


class Run:
    def __init__(self, folder):
        self.dir = pathlib.Path(folder)
        self.config = read_json(self.dir / "config.json")
        self.result = read_json(self.dir / "result.json")
        self.payload = self.config["strategies"][0]["payload"]
        self.run_id = self.config["engine"]["runId"]
        self.assets = [a["name"] for a in self.payload["assets"]]
        self.unified = self.payload["unified"]
        perps = {a["perp"] for a in self.payload["assets"]}
        self.funding_settled = any(s.get("marketKey") in perps for s in self.config["data"])
        self.venues = {v["venue"]: (v["accountType"], Decimal(v["startingBalances"][0].split()[0]))
                       for v in self.config["venues"]}
        self.start_total = sum(start for _, start in self.venues.values())
        self.fills = [{"t": secs(r["EventTime"]), "market": r["MarketKey"], "side": r["Side"],
                       "qty": Decimal(r["LastQty"]), "px": Decimal(r["LastPx"]),
                       "commission": Decimal(r["Commission"].split()[0]), "order": r["ClientOrderId"]}
                      for r in rows(self.dir / "fills.csv")]
        self.funding = [{"t": secs(r["Timestamp"]), "market": r["MarketKey"], "rate": Decimal(r["Rate"]),
                         "qty": Decimal(r["Quantity"]), "px": Decimal(r["Price"]), "amount": Decimal(r["Amount"])}
                        for r in rows(self.dir / "funding.csv")]
        self.charges = [(secs(r["Timestamp"]), Decimal(r["Amount"])) for r in rows(self.dir / "module_charges.csv")]
        self.equity = [(secs(r["Timestamp"]), Decimal(r["Equity"])) for r in rows(self.dir / "equity_USDT.csv")]
        self.risk = rows(self.dir / "risk_log.csv")
        self.events = rows(self.dir / "event_log.csv")
        self.orders = rows(self.dir / "orders.csv")


class Data:
    """The plain CSVs of one or several data folders (close-stamped bars, settlement-stamped funding)."""

    def __init__(self, folders, coins, first=0, last=1 << 62):
        self.bars, self.funding = {}, {}
        for coin in coins:
            for kind in ("spot", "perp"):
                series = {}
                for folder in folders:
                    with open(pathlib.Path(folder) / f"{coin.lower()}_{kind}_1h.csv", encoding="utf-8") as f:
                        next(f)
                        for line in f:
                            stamp, o, h, l, c, v = line.rstrip("\n").split(",")
                            t = secs(stamp)
                            if first < t <= last:
                                series[t] = (Decimal(o), Decimal(h), Decimal(l), Decimal(c), Decimal(v))
                self.bars[coin, kind] = series
            rates = {}
            for folder in folders:
                with open(pathlib.Path(folder) / f"{coin.lower()}_funding.csv", encoding="utf-8") as f:
                    next(f)
                    for line in f:
                        stamp, rate = line.split(",")[:2]
                        t = secs(stamp)
                        if first <= t < last:
                            rates[t] = Decimal(rate)
            self.funding[coin] = rates


def window_of(config):
    """(first, last) instant of the run's data: bars in (first, last], funding in [first, last)."""
    if "catalog_oos" in config["data"][0]["catalogPath"]:
        return secs("2023-01-01T00:00:00"), secs("2026-12-29T00:00:00")
    return secs("2021-01-01T00:00:00"), secs("2024-01-01T00:00:00")


VOLATILE = ("runId", "runStarted", "runFinished", "elapsedSeconds")


def replay_hash(folder):
    """Hash of everything a replay must reproduce: result.json without the volatile fields, plus both strategy logs."""
    result = json.loads((pathlib.Path(folder) / "result.json").read_text(encoding="utf-8-sig"), parse_float=str)
    for key in VOLATILE:
        result.pop(key, None)
    digest = hashlib.sha256(json.dumps(result, sort_keys=True).encode())
    for name in ("risk_log.csv", "event_log.csv"):
        digest.update((pathlib.Path(folder) / name).read_bytes())
    return digest.hexdigest()
