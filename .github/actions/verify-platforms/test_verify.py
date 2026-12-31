import unittest

from verify import require_main_ci


class ReleaseGateTests(unittest.TestCase):
    def setUp(self):
        self.sha = "a" * 40
        self.run = dict(id=45, head_sha=self.sha, head_branch="main", event="push",
                        status="completed", conclusion="success")
        self.runs = [self.run]
        self.jobs = [
            dict(name=name, head_sha=self.sha, status="completed", conclusion="success")
            for name in ("Build and test (ubuntu-latest)", "Build and test (windows-latest)",
                         "Build and test (macos-latest)", "Pack")
        ]

    def request(self, path):
        if path.endswith("/runs/45/jobs?filter=latest&per_page=100"):
            return {"total_count": len(self.jobs), "jobs": self.jobs}
        self.assertEqual(path, "repos/BYTEX-TRADE/bytex/actions/workflows/ci.yml/runs"
                         f"?event=push&branch=main&head_sha={self.sha}&per_page=1")
        return {"workflow_runs": self.runs}

    def check(self):
        return require_main_ci("BYTEX-TRADE/bytex", self.sha, self.request)

    def test_exact_main_push_with_all_required_jobs(self):
        self.jobs.append(dict(name="Unrelated optional job", conclusion="skipped"))
        self.assertEqual(45, self.check())

    def test_no_run_does_not_authorize_publication(self):
        self.runs.clear()
        with self.assertRaises(ValueError):
            self.check()

    def test_older_green_run_cannot_override_new_running_or_failed_attempt(self):
        self.runs.append(self.run.copy())
        for field, value in (("head_sha", "b" * 40), ("head_branch", "other"), ("event", "workflow_dispatch"),
                             ("status", "in_progress"), ("conclusion", "failure"), ("conclusion", None)):
            with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                self.runs[0] = dict(self.run, **{field: value})
                self.check()

    def test_every_platform_and_pack_must_pass_for_this_commit(self):
        for job in self.jobs:
            initial = job.copy()
            for field, value in (("status", "queued"), ("head_sha", "b" * 40), ("conclusion", "skipped"),
                                 ("conclusion", "failure"), ("conclusion", "cancelled"), ("name", "absent")):
                with self.subTest(job=initial["name"], field=field, value=value), self.assertRaises(ValueError):
                    job[field] = value
                    self.check()
                job.update(initial)

    def test_ambiguous_jobs_fail_closed(self):
        self.jobs.append(self.jobs[2].copy())
        with self.assertRaises(ValueError):
            self.check()


if __name__ == "__main__":
    unittest.main()
