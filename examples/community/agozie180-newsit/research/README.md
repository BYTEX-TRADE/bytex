# Optional historical reproduction
This is not the submission's generated-data fixture. Review applicable data-use terms first. The [dYdX Chain indexer](https://docs.dydx.exchange/concepts-architecture/indexer) makes historical public market and funding events available; bars are derived from actual indexed on-chain trades. No claim of unrestricted data redistribution or historical fill guarantees. No API key was needed in our original research. The source may revise or remove historical data, so exact input hashes are required.

From the pinned BYTEX checkout root, after installing Python NumPy and running the main fixture build, run below. The full study requires local storage and network. Do not append imports into an existing historical catalog.

```sh
P=examples/community/agozie180-newsit
python3 "$P/research/fetch.py" BTC-USD
python3 "$P/research/fetch.py" ETH-USD
python3 "$P/research/fetch_execution_minutes.py"
python3 "$P/research/verify_inputs.py"
python3 "$P/research/study.py"
python3 "$P/research/verify_selection.py"
python3 "$P/research/diagnostics.py" BTC-USD
python3 "$P/research/diagnostics.py" ETH-USD
python3 "$P/research/run_engine.py" prepare run
python3 "$P/research/verify_engine.py"
python3 "$P/research/run_minute_engine.py" prepare run
python3 "$P/research/verify_minutes.py"
python3 "$P/research/repeat_engine.py"
```

Source manifests identify every original request/window/hash. The public official calendar and provenance identify each actual Fed/BLS release timestamp. The source protocol and separate minute sensitivity were frozen before their respective outcome analyses; original retrospective caveats remain. The 120 parameter hypotheses were assessed in 2024/25, then the only fixed candidate was evaluated retrospectively in 2026. The later minute-resolution test is a post-selection stress, not a second untouched holdout. Original numeric results and their limitations are summarized in the main README. Data and reports generated locally under .newsit-v3/ must not be committed. If any input hash differs, report why the historical run is not identical rather than claiming prior figures. All generated-data fixture commands remain offline once normal dependencies are installed.
