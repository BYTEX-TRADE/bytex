"""Makes the committed result.json from the engine's report: everything as it is, but the two longest lists left empty.

`accounts` repeats the balance after each of 56,598 events and `funding` lists 51,041 payments. Together they are most of 31 MB.
Run from the repository root, after the rule's run.
"""
import json

with open("reports/seoul-price-rule/result.json", encoding="utf-8") as f:
    lines = f.read().split("\n")
for name in ("accounts", "funding"):
    first = lines.index(f'  "{name}": [')
    last = next(i for i in range(first, len(lines)) if lines[i] in ("  ]", "  ],"))
    lines[first:last + 1] = [f'  "{name}": []' + lines[last][3:]]
text = "\n".join(lines)
json.loads(text)
with open("examples/community/sireadell-seoul-price/result.json", "w", encoding="utf-8", newline="\n") as f:
    f.write(text)
