"""Run selected engine cases in separate directories, or the entire matrix."""
import json
import subprocess
import sys
from scenarios import EX
from extended import cases

MATRIX = dict(cases())

CLI = "src/Bytex.Cli/bin/Release/net10.0/bytex"
for case in sys.argv[1:] or MATRIX:
    if case not in MATRIX:
        raise ValueError(case)
    config = EX / "backtest.json"
    if case not in ("sample", "repeat"):
        config = EX / "obj" / (case + ".json")
        config.write_text(json.dumps(MATRIX[case], indent=2) + "\n")
    output = EX / "obj" / case
    with (EX / "obj" / (case + ".log")).open("w") as log:
        subprocess.run([CLI, "--plugins", EX / "bin/Release/net10.0", "backtest", "--config",
                        config, "--output", output], stdout=log, stderr=subprocess.STDOUT, check=True)
    print(case, flush=True)
