"""Works out the 100 receipts a second time, without Bytex and without .NET. Python 3.10 or newer, standard library only.

    python3 examples/community/mithileshofficial06-exit-pilot/check.py

It reads the lists of exits, payments and payout line readings and Binance's own price files (24 MB, downloaded when they
are missing, each compared with its checksum). From these it picks the validators, names the expected days and follows
each short from the first to the last minute. Only then does it open results/receipts.csv and compare.

Left out on purpose: what moving the cash costs. That is the transfers and the fees for realising gains on the way.
They are printed as the remaining difference.
"""
import csv, hashlib, io, sys, urllib.request, zipfile
from bisect import bisect_left
from datetime import datetime, timezone
from decimal import Decimal as D
from pathlib import Path

HERE = Path(__file__).resolve().parent
DATA = Path("data/exit-pilot")
ETH, SPOT_FEE, SHORT_FEE = D(32), D("0.001"), D("0.0005")
RESERVE = 6 * 3600
HALF = D("0.5")  # USDT for each receipt of about 134,000


def rows(path):
    with open(HERE / path, encoding="utf-8", newline="") as f:
        return list(csv.DictReader(f))


def utc(seconds):
    return datetime.fromtimestamp(seconds, timezone.utc).strftime("%Y-%m-%d %H:%M:%S")


def binance():
    """Opening and closing price of every minute for spot and perpetual, and the funding rates."""
    prices, funding = {"spot": {}, "perp": {}}, []
    for entry in rows("lists/downloads.csv"):
        if entry["set"] != "main":
            continue
        path = DATA / entry["file"]
        if not path.exists():
            path.parent.mkdir(parents=True, exist_ok=True)
            with urllib.request.urlopen(entry["url"], timeout=120) as answer:
                path.write_bytes(answer.read())
        content = path.read_bytes()
        if hashlib.sha256(content).hexdigest() != entry["sha256"]:
            sys.exit(f"{path} has another checksum than lists/downloads.csv says.")
        with zipfile.ZipFile(io.BytesIO(content)) as archive:
            lines = archive.read(archive.namelist()[0]).decode().splitlines()
        for c in (line.split(",") for line in lines if line[:1].isdigit()):
            # Binance writes milliseconds, and microseconds in its newer spot files.
            start = int(c[0]) // (10**6 if int(c[0]) >= 10**14 else 1000)
            if entry["file"].startswith("funding"):
                funding.append((start, D(c[2])))
            else:
                prices["spot" if "spot" in entry["file"] else "perp"][start] = (D(c[1]), D(c[4]))
    return prices["spot"], prices["perp"], sorted(funding)


class Line:
    """The payout line as it was known at one moment: laps of (validator number, time)."""

    def __init__(self, readings, now):
        self.laps, last = [[]], None
        for time, number in readings:
            if time > now:
                break
            if last is not None and number < last - 300_000:
                self.laps.append([])
            elif last is not None and number <= last:
                continue
            self.laps[-1].append((number, time))
            last = number
        self.highest = max(n for lap in self.laps for n, _ in lap)
        self.measured = self.newest_passes()

    def top(self, first, end):
        return max(lap[-1][0] for lap in self.laps[max(0, first):end])

    def passes(self, number):
        """Every time the line went past this number, drawn evenly between two readings."""
        found = []
        for k, lap in enumerate(self.laps):
            i = bisect_left(lap, (number, 0))
            if i == 0:
                if k == 0:
                    continue
                (a, t0), (b, t1), top = self.laps[k - 1][-1], lap[0], self.top(k - 3, k + 3)
                done, whole = top - a + number, top - a + b
                found.append(t0 + (t1 - t0) * (done / whole if whole > 0 else 0.5))
            elif i < len(lap):
                (a, t0), (b, t1) = lap[i - 1], lap[i]
                found.append(t0 + (t1 - t0) * (number - a) / max(1, b - a))
            elif k + 1 < len(self.laps):
                (a, t0), (b, t1), top = lap[-1], self.laps[k + 1][0], max(number, self.top(k - 2, k + 4))
                found.append(t0 + (t1 - t0) * (number - a) / max(1, top - a + b))
        return found

    def newest_passes(self):
        for number, time in (reading for lap in reversed(self.laps) for reading in reversed(lap)):
            passes = [p for p in self.passes(number) if p <= time + 1]
            if len(passes) > 1:
                return passes
        sys.exit("The payout line has not finished a lap yet.")

    def turn(self, validator, not_before):
        """The laps go on changing by 1 / 2.5 of the distance between the last one and the average of the last six."""
        m, turn = self.measured, (self.passes(validator) or self.passes(min(validator, self.highest)))[-1]
        lap = m[-1] - m[-2]
        change = (lap - (m[-1] - m[-7]) / 6) / 2.5 if len(m) > 6 else 0
        while True:
            lap += change
            turn += lap
            if turn >= not_before:
                return turn


def receipts():
    spot, perp, funding = binance()
    readings = [(int(r["time"]), int(r["last_validator"])) for r in rows("lists/payout-line.csv")]
    payments, owners = {}, {}
    for p in rows("lists/payments.csv"):
        payments.setdefault(int(p["validator"]), []).append((int(p["time"]), D(p["eth"])))
    for e in rows("lists/exits.csv"):
        owners.setdefault(e["day"], []).append((int(e["asked"]), int(e["validator"]), int(e["unlock"])))
    for day, exits in sorted(owners.items()):
        asked, line = exits[0][0], Line(readings, exits[0][0])
        _, validator, unlock = min(exits, key=lambda e: line.turn(e[1], e[2] + RESERVE))
        paid = min(time for time, eth in payments[validator] if time >= unlock and eth >= 16)
        # The promise is the last closing price before the exit. The short opens one full minute later and closes with the sale.
        price = spot[asked // 60 * 60 - 60][1]
        opens, sells = asked // 60 * 60 + 60, (paid + 1800) // 60 * 60 + 60
        entry, cover, sale = perp[opens][0], perp[sells][0], ETH * spot[sells][0]
        received = sum(ETH * perp[t // 60 * 60 - 60][1] * rate for t, rate in funding if opens < t <= sells)
        yield {
            "day": day, "validator": validator, "asked_utc": utc(asked), "promised_price": f"{price:.2f}", "promised": ETH * price, "unlock_utc": utc(unlock),
            "expected_utc": utc(round(line.turn(validator, unlock))), "paid_utc": utc(paid), "sold_utc": utc(sells + 60), "sale": sale,
            "sale_fee": sale * SPOT_FEE, "short_gain": ETH * (entry - cover), "funding": received, "short_fees": ETH * (entry + cover) * SHORT_FEE,
        }


def main():
    mine, submitted = list(receipts()), rows("results/receipts.csv")
    assert [r["day"] for r in mine] == [r["day"] for r in submitted]
    print(f"{len(mine)} receipts worked out from prices and lists\n")
    good = True
    for name in ("validator", "promised_price", "unlock_utc", "expected_utc", "paid_utc", "sold_utc"):
        same = sum(str(a[name]) == b[name] for a, b in zip(mine, submitted))
        good &= same == len(mine)
        print(f"{name:15} the same in {same} of {len(mine)}")
    for name in ("promised", "sale", "sale_fee", "short_gain", "funding"):
        apart = max(abs(a[name] - D(b[name])) for a, b in zip(mine, submitted))
        good &= apart < HALF
        print(f"{name:15} at most {apart:.2f} USDT apart")
    rest, percent, alone = [], [], []
    for a, b in zip(mine, submitted):
        delivered = a["sale"] - a["sale_fee"] + a["short_gain"] + a["funding"] - a["short_fees"]
        rest.append(delivered - D(b["delivered"]))
        percent.append(100 * (delivered / a["promised"] - 1))
        alone.append(100 * ((a["sale"] - a["sale_fee"]) / a["promised"] - 1))
    moving = [D(b["transfers"]) + D(b["short_fees"]) - a["short_fees"] for a, b in zip(mine, submitted)]
    print(f"\ndelivered: {min(rest):.2f} to {max(rest):.2f} USDT more than in Bytex, because moving the cash is left out")
    apart = max(abs(r - m) for r, m in zip(rest, moving))
    print(f"           with that, at most {apart:.2f} USDT apart")
    print(f"\nwithin 1% of the promise: {sum(abs(p) <= 1 for p in percent)} of {len(percent)} with ExitPilot ({min(percent):+.2f}% to {max(percent):+.2f}%), "
          f"{sum(abs(p) <= 1 for p in alone)} of {len(alone)} without ({min(alone):+.1f}% to {max(alone):+.1f}%)")
    print("\nBoth calculations agree." if good and apart < HALF else "\nThe two calculations differ.")
    return 0 if good and apart < HALF else 1


if __name__ == "__main__":
    sys.exit(main())
