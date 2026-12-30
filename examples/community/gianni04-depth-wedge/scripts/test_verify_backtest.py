"""Every check of verify_backtest.py must pass on a consistent synthetic report and fail on a tampered one.

    python -B -m unittest discover -s examples/community/gianni04-depth-wedge/scripts

All data here is invented (2023 sample days); no market file is read.
"""
import contextlib, copy, datetime as dt, gzip, io, json, pathlib, shutil, sys, tempfile, unittest
from decimal import Decimal

sys.dont_write_bytecode = True
HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import verify_backtest as vb
from audit_checks import SEC, drawdown, round8
from audit_stats import deflated_sharpe, sharpe

DAYS = [dt.date(2023, m, 1) for m in range(1, 13)]
FUNDED = None  # set below: (day 1, 08:00)


def ns(day, clock):
    h, m, s = (int(x) for x in clock.split(":"))
    return (int(dt.datetime(day.year, day.month, day.day, tzinfo=dt.timezone.utc).timestamp())
            + h * 3600 + m * 60 + s) * SEC


FUNDED = ns(DAYS[0], "08:00:00")
TRIPS = [  # day, entry order time, exit order time, direction, quantity, entry price, exit price
    (DAYS[0], "07:00:00", "09:00:00", 1, "0.1000", "20000.0", "20100.0"),
    (DAYS[1], "10:00:00", "10:30:00", -1, "0.1000", "23000.0", "23050.0"),
]


def build(config, trips=TRIPS, funded=FUNDED):
    """A consistent result.json for a configuration (fees and entry mode are read from it)."""
    venue, payload = config["venues"][0], config["strategies"][0]["payload"]
    maker_rate = Decimal(str(venue.get("fees", {}).get("maker", "0.0002")))
    taker_rate = Decimal(str(venue.get("fees", {}).get("taker", "0.0005")))
    maker = payload["entryMode"] == "postOnly"
    orders, fills, positions, funding, curve = [], [], [], [], [Decimal(10000)]
    balance, fees = Decimal(10000), Decimal(0)
    stamps = [ns(trips[0][0], "00:00:30")]

    def order(created, side, kind, qty, filled, ended, status):
        key = f"O-{len(orders) + 1}"
        orders.append({"clientOrderId": key, "side": side, "type": kind, "quantity": qty, "filledQuantity": filled,
                       "status": status, "createdTime": created, "tsLast": ended})
        return key

    def fill(key, when, side, qty, price, is_maker):
        nonlocal fees
        fee = round8(round8(Decimal(qty) * Decimal(price)) * (maker_rate if is_maker else taker_rate))
        fees += fee
        fills.append({"tradeId": f"T-{len(fills) + 1}", "clientOrderId": key, "side": side, "lastQty": qty,
                      "lastPx": price, "commission": f"{fee} USDT",
                      "liquiditySide": "maker" if is_maker else "taker", "eventTime": when})
        return fee

    if maker:  # one cancelled maker entry
        order(ns(trips[0][0], "06:00:00"), "buy", "limit", "0.1000", "0.0000", ns(trips[0][0], "06:05:01"), "canceled")
    for day, enter, leave, way, qty, first, second in trips:
        sides = ("buy", "sell") if way > 0 else ("sell", "buy")
        sent, filled = ns(day, enter), ns(day, enter) + (30 if maker else 1) * SEC
        key = order(sent, sides[0], "limit" if maker else "market", qty, qty, filled, "filled")
        paid = fill(key, filled, sides[0], qty, first, maker)
        out = ns(day, leave)
        key = order(out, sides[1], "market", qty, qty, out + SEC, "filled")
        paid += fill(key, out + SEC, sides[1], qty, second, False)
        held = Decimal(0)
        if filled < funded <= out + SEC:
            amount = round8(-way * Decimal(qty) * Decimal("20010.0") * Decimal("0.0001"))
            funding.append({"timestamp": funded, "rate": "0.0001", "quantity": str(way * Decimal(qty)),
                            "price": "20010.0", "amount": str(amount)})
            held = amount
        gross = way * (Decimal(second) - Decimal(first)) * Decimal(qty)
        positions.append({"entrySide": "long" if way > 0 else "short", "peakQuantity": qty,
                          "realizedPnl": f"{round8(gross - paid)} USDT", "tsOpened": filled, "tsClosed": out + SEC,
                          "exitReason": "market"})
        balance += gross - paid + held
        curve.append(balance)
        stamps.append(out + SEC)
    total = str(balance - 10000)
    return {
        "runId": config["engine"]["runId"], "faultedStrategies": [], "liquidations": [], "totalOrders": len(orders),
        "simulation": ["bookDepth"], "applied": ["bookDepth"], "orders": orders, "fills": fills,
        "positions": positions, "funding": funding, "accounts": [{"total": str(balance)}],
        "currencies": [{"currency": "USDT", "startingBalance": "10000", "endingBalance": str(balance),
                        "realizedPnl": total, "unrealizedPnl": "0", "totalPnl": total,
                        "totalCommissions": str(fees), "maxDrawdown": str(drawdown(curve, Decimal(10000)))}],
        "equityCurves": {"USDT": [{"timestamp": t, "equity": str(v)} for t, v in zip(stamps, curve)]},
    }


def summary(result):
    entries = sum(1 for o in result["orders"] if o["type"] == "limit")
    return {"EntriesSubmitted": entries, "EntriesFilled": len(result["positions"]), "Fills": len(result["fills"]),
            "ToxicCancels": 0, "OffLadderCancels": 0, "TtlCancels": 1, "ReversedCancels": 0, "Repegs": 0,
            "Rejected": 0}


class Project:
    """A temporary copy of the example folder's JSON files plus synthetic data and reports."""

    def __init__(self, folder, vault="is", days=DAYS, trips=TRIPS):
        self.vault, funded = vault, ns(days[0], "08:00:00")
        self.root = pathlib.Path(folder)
        self.example = self.root / "example"
        (self.example / "configs").mkdir(parents=True)
        for name in ("backtest.json", "instrument.json", "configs/falsification-runs.json",
                     "configs/trial-ledger.json"):
            shutil.copy(vb.ROOT / name, self.example / name)
        books = self.root / "data" / "agg" / vault
        books.mkdir(parents=True)
        for day in days:
            with gzip.open(books / f"book_{day}.csv.gz", "wt", newline="") as f:
                f.write("t_us,ap0,as0,bp0,bs0\n1,20000.1,1,19999.9,1\n2,20100.1,1,20099.9,1\n")
        with open(self.root / "data" / f"funding_{vault}.csv", "w", newline="") as f:
            f.write("timestamp,rate\n")
            for day in days:
                for clock in ("00:00:00", "08:00:00", "16:00:00"):
                    when = ns(day, clock)
                    f.write(f"{when // 1_000_000},{'0.0001' if when == funded else '0'}\n")
        self.baseline = json.loads((self.example / "backtest.json").read_text())
        self.configs = json.loads((self.example / "configs" / "falsification-runs.json").read_text())
        self.result = build(self.baseline, trips, funded)
        self.put("main/result.json", self.result)
        (self.root / "main" / "fills.csv").write_text("a\n1\n")
        shutil.copytree(self.root / "main", self.root / "second")
        for config in self.configs:
            self.put(f"runs/{config['engine']['runId']}/result.json", build(config, trips, funded))
        self.log(summary(self.result))

    def put(self, name, value):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(value))

    def log(self, counters):
        (self.root / "cli.log").write_text(f"info: x DEPTHWEDGE_SUMMARY {json.dumps(counters)}\n")

    def verify(self):
        """Runs the auditor's command line; returns (exit code, {(scope, check): passed})."""
        out = self.root / "out.json"
        previous, vb.ROOT = vb.ROOT, self.example
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                code = vb.main([str(self.root / "main" / "result.json"), "--second", str(self.root / "second"),
                                "--runs", str(self.root / "runs"), "--log", str(self.root / "cli.log"),
                                "--vault", self.vault, "--data-dir", str(self.root / "data"), "--ledger",
                                "--json", str(out)])
        finally:
            vb.ROOT = previous
        return code, {(c["scope"], c["check"]): c["pass"] for c in json.loads(out.read_text())["checks"]}


def main_result(change):
    """Tamper with the audited result.json."""
    def apply(project):
        result = copy.deepcopy(project.result)
        change(result)
        project.put("main/result.json", result)
    return apply


def rebuilt(trips):
    return lambda project: project.put("main/result.json", build(project.baseline, trips))


def currency(key, value):
    return main_result(lambda r: r["currencies"][0].update({key: value}))


def config_change(index, change):
    def apply(project):
        configs = copy.deepcopy(project.configs)
        change(configs[index])
        project.put("example/configs/falsification-runs.json", configs)
    return apply


def stop_bps(config):
    config["strategies"][0]["payload"]["stopBps"] = 81


def seven_trips():
    return [(DAYS[0], f"{h:02d}:00:00", f"{h:02d}:10:00", 1, "0.1000", "20000.0", "20000.0") for h in range(10, 17)]


def late_entry(r):
    when = ns(DAYS[1], "23:55:00")
    r["fills"][2]["eventTime"] = when


def overlap(r):
    r["orders"][0]["tsLast"] = ns(DAYS[0], "07:00:10")


def edit(name, change):
    def apply(project):
        path = project.root / name
        path.write_text(change(path.read_text()))
    return apply


TAMPERS = {
    ("result", "no faulted strategy"): main_result(lambda r: r.update(faultedStrategies=["x"])),
    ("result", "no liquidation"): main_result(lambda r: r.update(liquidations=[{}])),
    ("result", "bookDepth in simulation and applied"): main_result(lambda r: r.update(applied=[])),
    ("result", "fills on price and size increments"): main_result(lambda r: r["fills"][0].update(lastPx="20000.05")),
    ("result", "commissions = fills x fee rate"):
        main_result(lambda r: r["fills"][0].update(commission="0.40000001 USDT")),
    ("result", "orders agree with their fills"):
        main_result(lambda r: r["orders"][1].update(filledQuantity="0.0900")),
    ("result", "one position at a time, never a flip"):
        main_result(lambda r: r["fills"][1].update(lastQty="0.3000")),
    ("result", "one working entry at most, none while in a position"): main_result(overlap),
    ("result", "positions = positions rebuilt from raw fills"):
        main_result(lambda r: r["positions"][0].update(realizedPnl="1 USDT")),
    ("result", "flat at the end of every day"): main_result(lambda r: r["fills"].pop()),
    ("result", "entry orders created within 00:15-23:30 plus latency"):
        main_result(lambda r: r["orders"][1].update(createdTime=ns(DAYS[0], "00:05:00"))),
    ("result", "after 23:50 only the reducing market flatten fills"): main_result(late_entry),
    ("result", "at most 6 entries per day"): rebuilt(seven_trips()),
    ("result", "entries match the entry mode (maker unless taker run)"):
        main_result(lambda r: r["fills"][0].update(liquiditySide="taker")),
    ("result", "trading days are sampled first-of-month days of the vault"):
        rebuilt([(dt.date(2023, 1, 2), "07:00:00", "09:00:00", 1, "0.1000", "20000.0", "20100.0")]),
    ("result", "funding = -position x price x rate, rates from the data"):
        main_result(lambda r: r["funding"][0].update(amount="-0.2")),
    ("result", "no funding time missed while holding a position"):
        main_result(lambda r: r.update(funding=[])),
    ("result", "starting balance"): currency("startingBalance", "9000"),
    ("result", "accounting: start + price PnL - fees + funding = final balance"):
        main_result(lambda r: r["currencies"][0].update(
            endingBalance=str(Decimal(r["currencies"][0]["endingBalance"]) + Decimal("0.00000001")))),
    ("result", "reported PnL and commissions match the fills"): currency("totalCommissions", "1"),
    ("result", "last account row = final balance"): main_result(lambda r: r.update(accounts=[{"total": "1"}])),
    ("result", "equity curve ends at the final balance"):
        main_result(lambda r: r["equityCurves"]["USDT"][-1].update(equity="1")),
    ("result", "max drawdown = recomputed from the equity curve"): currency("maxDrawdown", "0.5"),
    ("result", "audit completed"): main_result(lambda r: r.pop("fills")),
    ("result", "runId is a declared run"): main_result(lambda r: r.update(runId="depth-wedge-tuned")),
    ("result", "result.json present"): lambda p: (p.root / "main" / "result.json").unlink(),
    ("result", "statistics computed"):
        edit("example/configs/trial-ledger.json", lambda t: t.replace('"trials": 144', '"trials": "x"')),
    ("result", "log holds exactly one DEPTHWEDGE_SUMMARY"): edit("cli.log", lambda t: t + t),
    ("result", "log counters agree with result.json"): lambda p: p.log({**summary(p.result), "Fills": 5}),
    ("determinism", "canonical result.json identical"):
        edit("second/result.json", lambda t: t.replace('"totalOrders": 5', '"totalOrders": 5.0')),
    ("determinism", "CSV files identical"): edit("second/fills.csv", lambda t: t + "2\n"),
    ("runs", "audited result = run 01 (runId ignored)"):
        edit("runs/depth-wedge-01-baseline/result.json", lambda t: t.replace("{", '{"iterations": 1, ', 1)),
    ("configs", "exactly the six declared runs"): lambda p: p.put("example/configs/falsification-runs.json",
                                                                 p.configs[:5]),
    ("configs", "backtest.json = run 01 except runId"): config_change(0, stop_bps),
    ("configs", "02-ablation-l1-only differs only as declared"): config_change(1, stop_bps),
    ("configs", "03-ablation-no-queueshield differs only as declared"): config_change(2, stop_bps),
    ("configs", "04-ablation-taker differs only as declared"): config_change(3, stop_bps),
    ("configs", "05-placebo-inverted-book differs only as declared"): config_change(4, stop_bps),
    ("configs", "06-fee-stress differs only as declared"):
        config_change(5, lambda c: c["venues"][0]["fees"].update(taker=0.0005)),
    ("data", "every sample day has a book aggregate"):
        lambda p: (p.root / "data" / "agg" / "is" / "book_2023-12-01.csv.gz").unlink(),
    ("data", "three funding rates per sample day"):
        edit("data/funding_is.csv", lambda t: t.rsplit("\n", 2)[0] + "\n"),
    ("data", "funding rates readable"): lambda p: (p.root / "data" / "funding_is.csv").unlink(),
}
# The same per-run checks are applied to each of the six runs.
RUN_SCOPE_TAMPER = ("03-ablation-no-queueshield", "no liquidation",
                    edit("runs/depth-wedge-03-ablation-no-queueshield/result.json",
                         lambda t: t.replace('"liquidations": []', '"liquidations": [{}]')))


class VerifierTest(unittest.TestCase):
    def test_consistent_report_passes_every_check(self):
        with tempfile.TemporaryDirectory() as folder:
            code, checks = Project(folder).verify()
        self.assertEqual([k for k, ok in checks.items() if not ok], [])
        self.assertEqual(code, 0)
        untested = {k for k in checks if k[0] == "result"} - set(TAMPERS)
        untested |= {k for k in checks if k[0] in ("configs", "data", "determinism", "runs")} - set(TAMPERS)
        self.assertEqual(untested, set(), "a check without a tamper test")

    def test_every_tamper_fails_its_own_check(self):
        for key, tamper in [*TAMPERS.items(), ((RUN_SCOPE_TAMPER[0], RUN_SCOPE_TAMPER[1]), RUN_SCOPE_TAMPER[2])]:
            with self.subTest(check=key), tempfile.TemporaryDirectory() as folder:
                project = Project(folder)
                tamper(project)
                code, checks = project.verify()
                self.assertIs(checks.get(key), False, f"{key} did not fail")
                self.assertEqual(code, 1)

    def test_taker_fees_stress_and_determinism_ignores_timestamps(self):
        with tempfile.TemporaryDirectory() as folder:
            project = Project(folder)
            project.put("main/result.json", {**project.result, "runStarted": 1, "elapsedSeconds": 2})
            project.put("second/result.json", {**project.result, "runStarted": 3, "elapsedSeconds": 4})
            code, _ = project.verify()
        self.assertEqual(code, 0)

    def test_out_of_sample_report_and_yearly_table(self):
        days = [dt.date(y, m, 1) for y in (2024, 2025, 2026) for m in range(1, 13)]
        trips = [(days[0], *TRIPS[0][1:]), (days[12], *TRIPS[1][1:]),
                 (days[24], "07:00:00", "09:00:00", 1, "0.1000", "30000.0", "29000.0")]
        with tempfile.TemporaryDirectory() as folder:
            project = Project(folder, "oos", days, trips)
            code, checks = project.verify()
            report = json.loads((project.root / "out.json").read_text())
        self.assertEqual([k for k, ok in checks.items() if not ok], [])
        self.assertEqual(code, 0)
        table = report["runs"]["result"]["statistics"]["years"]
        self.assertEqual(list(table), ["2024", "2025", "2026", "total"])
        # gross - maker fee - taker fee + funding: 10-0.4-1.005-0.2001; -5-0.46-1.1525; -100-0.6-1.45
        self.assertEqual([Decimal(table[y]["netPnl"]) for y in ("2024", "2025", "2026")],
                         [Decimal("8.3949"), Decimal("-6.6125"), Decimal("-102.05")])
        self.assertEqual(Decimal(table["total"]["netPnl"]), Decimal("-100.2676"))
        self.assertEqual(Decimal(table["2025"]["maxDrawdown"]), Decimal("6.6125"))
        self.assertEqual(Decimal(table["2026"]["maxDrawdown"]), Decimal("102.05"))
        self.assertEqual(table["total"]["sampledDays"], 36)
        self.assertAlmostEqual(table["2025"]["buyAndHoldPercent"], (1.005 ** 12 - 1) * 100)
        self.assertAlmostEqual(table["total"]["buyAndHoldPercent"], (1.005 ** 36 - 1) * 100)

    def test_opening_fill_one_second_after_2350_fails(self):
        with tempfile.TemporaryDirectory() as folder:
            project = Project(folder)
            main_result(lambda r: r["fills"][2].update(eventTime=ns(DAYS[1], "23:50:01")))(project)
            _, checks = project.verify()
        self.assertIs(checks[("result", "after 23:50 only the reducing market flatten fills")], False)

    def test_sharpe_and_deflated_sharpe(self):
        values = [1.0, -1.0, 2.0, 0.0, 1.0, 0.0]
        self.assertAlmostEqual(sharpe(values), 0.5 / (5.5 / 5) ** 0.5)
        self.assertEqual(sharpe([0.0, 0.0]), 0.0)
        few, many = (deflated_sharpe(values, n, 0.04) for n in (2, 1000))
        self.assertGreater(many["expectedMaxSharpe"], few["expectedMaxSharpe"])
        self.assertLess(many["deflatedSharpe"], few["deflatedSharpe"])


if __name__ == "__main__":
    unittest.main()
