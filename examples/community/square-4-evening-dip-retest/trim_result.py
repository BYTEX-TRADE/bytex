#!/usr/bin/env python3
"""Copies an Engine result.json, keeping one equity point per UTC day (the last). Everything else stays byte for byte.

  python trim_result.py reports/<run-id>/result.json <output.json>

The full file has an equity point for each five-minute candle and is about 50 MB. The file is edited as text because
reading its numbers into Python and writing them back would drop digits the Engine wrote.
"""
import json
import pathlib
import re
import sys

DAY = 86_400_000_000_000
POINT = re.compile(r'\{\s*"timestamp": (\d+),\s*"equity": [^{}]*\}(,?)')

text = pathlib.Path(sys.argv[1]).read_text(encoding="utf-8-sig")
points = list(POINT.finditer(text))
kept, position = [], 0
for point, following in zip(points, points[1:] + [None]):
    same_curve = point[2] == ","
    if same_curve and int(following[1]) // DAY == int(point[1]) // DAY:
        kept.append(text[position:point.start()].rstrip())
        position = point.end()
kept.append(text[position:])
trimmed = "".join(kept)

before, after = json.loads(text), json.loads(trimmed)
before.pop("equityCurves"), after.pop("equityCurves")
if before != after:
    sys.exit("trimming changed something other than the equity curve")
pathlib.Path(sys.argv[2]).write_bytes(trimmed.replace("\r\n", "\n").encode())
