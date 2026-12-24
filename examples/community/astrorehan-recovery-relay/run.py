"""Run the engine scenarios in isolated output directories."""
import json
import subprocess
import sys
from scenarios import EX, CASES, configuration

CLI = "src/Bytex.Cli/bin/Release/net10.0/bytex"
for case in sys.argv[1:] or CASES:
    if case not in CASES:
        raise ValueError(case)
    config = EX / "backtest.json"
    if case not in ("sample", "repeat"):
        config = EX / "obj" / (case + ".json")
        config.write_text(json.dumps(configuration(case), indent=2) + "\n")
    output = EX / "obj" / case
    with (EX / "obj" / (case + ".log")).open("w") as log:
        subprocess.run([CLI, "--plugins", EX / "bin/Release/net10.0", "backtest", "--config",
                        config, "--output", output], stdout=log, stderr=subprocess.STDOUT, check=True)
    print(case, flush=True)
