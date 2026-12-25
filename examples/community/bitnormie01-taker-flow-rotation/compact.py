"""Makes the submitted result.json out of the engine's, or checks a new run against it.

    python compact.py <engine's result.json> result.json            writes it
    python compact.py <engine's result.json> --check result.json    compares, figure by figure

The engine's file is about 80 MB. Two tables are left empty here: "accounts", the balance after every single event, and
"funding", every single payment. Everything else is the engine's own text with the indentation taken out.
Standard library only.
"""
import json, re, sys

DROPPED = ("accounts", "funding")
TIMING = ("runStarted", "runFinished", "elapsedSeconds")


def compact(path):
    """The top-level members in order, each as text."""
    members, name, lines = {}, None, []
    with open(path, encoding="utf-8-sig") as f:
        for line in f:
            start = re.match(r'  "(\w+)": ?', line)
            if start:
                name, lines = start[1], []
                members[name] = lines
                line = line[start.end():]
            elif line.rstrip() in ("{", "}"):
                continue
            if name not in DROPPED:
                # A row of a table starts a line of its own; whatever is inside it follows on.
                lines.append(("\n" if re.match(r"    [{\"]", line) else "") + line.strip())
    out = {k: "".join(v).rstrip().removesuffix(",") for k, v in members.items()}
    return {k: "[]" if k in DROPPED else v for k, v in out.items()}


def main():
    new = compact(sys.argv[1])
    if sys.argv[2] != "--check":
        with open(sys.argv[2], "w", encoding="utf-8", newline="\n") as f:
            f.write("{\n" + ",\n".join(f'"{k}":{v}' for k, v in new.items()) + "\n}\n")
        return 0
    # Numbers are compared as they are written, so not even the last digit may differ.
    new = json.loads("{" + ",".join(f'"{k}":{v}' for k, v in new.items()) + "}", parse_float=str, parse_int=str)
    with open(sys.argv[3], encoding="utf-8") as f:
        old = json.load(f, parse_float=str, parse_int=str)
    keys = [k for k in old | new if k not in TIMING + DROPPED]
    different = [k for k in keys if new.get(k) != old.get(k)]
    print("compared:", ", ".join(keys))
    print("different:", ", ".join(different) or "nothing")
    return 1 if different else 0


if __name__ == "__main__":
    sys.exit(main())
