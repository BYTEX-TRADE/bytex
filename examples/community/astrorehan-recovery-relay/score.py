"""Score every frozen criterion directly from reproduced outputs."""
import csv
from decimal import Decimal as D
from scenarios import EX


def read(name):
    with (EX / "obj" / (name + ".csv")).open() as f:
        return list(csv.DictReader(f))


engine = {row["case"]: row for row in read("engine")}
matched = next(r for r in read("matched") if (r["lag"], r["window"], r["budget"]) == ("1", "112", "1"))


def gain(case):
    return D(engine[case]["return_pct"])


def loss(case):
    return D(engine[case]["max_dd_pct"])


tests = {
    "Historical comparison": gain("full") > D("694.948959") and loss("full") < D("31.515652"),
    "Later period": gain("later") > 0 and loss("later") < loss("later-depth"),
    "Transfer": gain("transfer") > max(D(0), gain("transfer-depth")),
    "Stability": int(matched["lower_dd"]) > 42 and int(matched["over_cap"]) == 0,
}
for name, passed in tests.items():
    print("PASS" if passed else "MISS", name)
assert len(engine) == 33
assert len(read("participation")) == 12
assert all(int(row["bounded_fills"]) == 1 for row in read("participation"))
print("Verified fills", sum(int(row["fills"]) for row in engine.values()))
print("Verified equity marks", sum(int(row["marks"]) for row in engine.values()))
