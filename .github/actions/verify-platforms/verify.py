"""Require the successful main push CI for the exact release revision."""

import json
import os
import subprocess


REQUIRED = {
    "Build and test (ubuntu-latest)",
    "Build and test (windows-latest)",
    "Build and test (macos-latest)",
    "Pack",
}


def api(endpoint):
    return json.loads(subprocess.check_output(["gh", "api", endpoint], text=True))


def require_main_ci(repository, revision, request=api):
    base = f"repos/{repository}/actions"
    result = request(
        f"{base}/workflows/ci.yml/runs?event=push&branch=main&head_sha={revision}&per_page=1"
    )
    runs = result["workflow_runs"]
    if not runs:
        raise ValueError(f"No main push CI found for {revision}")
    run = runs[0]
    if (run["head_sha"] != revision or run["head_branch"] != "main"
            or run["event"] != "push" or run["status"] != "completed"
            or run["conclusion"] != "success"):
        raise ValueError(f"Main CI has not passed for {revision}")
    jobs = request(f"{base}/runs/{run['id']}/jobs?filter=latest&per_page=100")
    if jobs["total_count"] != len(jobs["jobs"]):
        raise ValueError("Incomplete CI job list")
    for name in sorted(REQUIRED):
        matches = [job for job in jobs["jobs"] if job["name"] == name]
        if (len(matches) != 1 or matches[0]["head_sha"] != revision
                or matches[0]["status"] != "completed" or matches[0]["conclusion"] != "success"):
            raise ValueError(f"Missing or unsuccessful required job for {revision}: {name}")
    return run["id"]


if __name__ == "__main__":
    sha = os.environ["GITHUB_SHA"]
    run_id = require_main_ci(os.environ["GITHUB_REPOSITORY"], sha)
    print(f"Verified Linux, Windows, macOS and package checks for {sha} in main CI {run_id}")
