"""Compare two independent BYTEX runs with each other and the published result."""

import argparse
import json
from decimal import Decimal
from pathlib import Path

CSV_FILES = {
    "accounts.csv", "equity_ETH.csv", "equity_USDT.csv",
    "fills.csv", "orders.csv", "positions.csv",
}


def result(path):
    report = json.loads(path.read_bytes(), parse_float=Decimal)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        del report[key]
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("first", type=Path)
    parser.add_argument("second", type=Path)
    args = parser.parse_args()
    if args.first.samefile(args.second):
        raise SystemExit("Pass two different run directories")

    expected = result(Path(__file__).with_name("result.json"))
    for directory in (args.first, args.second):
        if {p.name for p in directory.glob("*.csv")} != CSV_FILES:
            raise SystemExit(f"Unexpected set of CSV reports in {directory}")
        actual = result(directory / "result.json")
        if actual != expected:
            keys = sorted(k for k in actual.keys() | expected.keys()
                          if k not in actual or k not in expected or actual[k] != expected[k])
            raise SystemExit(f"{directory}/result.json differs in {keys}")

    for name in sorted(CSV_FILES):
        if (args.first / name).read_bytes() != (args.second / name).read_bytes():
            raise SystemExit(f"CSV mismatch in {name}")
    print("Six byte-identical CSVs. Both results match the published JSON except for host timing.")


if __name__ == "__main__":
    main()
