# Standalone Newsit repository

This repository may be browsed on its own but the strategy builds against the BYTEX Engine, not a mock engine or custom trading SDK.

1. Install .NET 10 SDK and Python 3.10+ (no paid API or credential needed for the fixture).
2. Clone the official engine in a sibling directory and use the exact verified revision:

```sh
git clone https://github.com/BYTEX-TRADE/bytex.git bytex-newsit-engine
cd bytex-newsit-engine
git checkout 0cc833dadc17d5e616a2109f1c7f184541184ab8
cd ..
```

3. Assuming your standalone Newsit repository is the sibling directory named `Newsit`, copy its complete source tree into the following path (excluding Git metadata):

```sh
mkdir -p bytex-newsit-engine/examples/community/agozie180-newsit
git -C Newsit archive HEAD | tar -x -C bytex-newsit-engine/examples/community/agozie180-newsit
cd bytex-newsit-engine
python3 examples/community/agozie180-newsit/scripts/judge.py all
```

PowerShell (same sibling names):

```powershell
New-Item -ItemType Directory -Force bytex-newsit-engine/examples/community/agozie180-newsit
Get-ChildItem Newsit -Force | Where-Object Name -ne '.git' | Copy-Item -Destination bytex-newsit-engine/examples/community/agozie180-newsit -Recurse
Set-Location bytex-newsit-engine
py -3 examples/community/agozie180-newsit/scripts/judge.py all
```

Only copy a clean standalone checkout (no local build output or private data). The checked-in `result.json` is generated-data fixture evidence, not historical P&L. The optional historical study requires fetching your own data and reviewing source rights. See README.md.
