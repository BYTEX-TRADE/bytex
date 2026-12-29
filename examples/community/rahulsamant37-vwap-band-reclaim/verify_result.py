#!/usr/bin/env python3
"""Compare a fresh Engine replay with the submitted result, ignoring wall time."""

import json
import sys
from decimal import Decimal
from pathlib import Path

REFERENCE = Path(__file__).with_name("result.json")
REPLAY = Path("reports/community-vwap-band-reclaim/result.json")


def read_result(path):
    with path.open(encoding="utf-8") as stream:
        result = json.load(stream, parse_float=Decimal)
    for key in ("runStarted", "runFinished", "elapsedSeconds"):
        del result[key]
    return result


def main():
    expected = read_result(REFERENCE)
    actual = read_result(REPLAY)
    if actual.get("faultedStrategies") != [] or actual.get("iterations") != 40320:
        sys.exit("Check the strategy faults and the February 2025 input coverage.")
    differences = sorted(key for key in expected.keys() | actual.keys()
                         if key not in expected or key not in actual or expected[key] != actual[key])
    if differences:
        sys.exit("Result mismatch in " + ", ".join(differences))
    print("Replay matches the saved result, including fills, positions and equity curves.")


if __name__ == "__main__":
    main()
