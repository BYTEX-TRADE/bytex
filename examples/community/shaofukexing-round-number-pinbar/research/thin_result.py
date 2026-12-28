#!/usr/bin/env python3
"""Keeps the last equity sample of each UTC day in an Engine result.json; every other field is untouched."""
import json
import sys

DAY_NANOS = 86_400_000_000_000

source, target = sys.argv[1:]
with open(source) as f:
    result = json.load(f)
for currency, curve in result["equityCurves"].items():
    result["equityCurves"][currency] = list({point["timestamp"] // DAY_NANOS: point for point in curve}.values())
with open(target, "w") as f:
    json.dump(result, f, indent=1)
    f.write("\n")
