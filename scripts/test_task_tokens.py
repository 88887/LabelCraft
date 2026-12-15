import json
import sqlite3
import unittest
from task_tokens import collect, summarize, codex_counts, estimate, report


class TokenTests(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(":memory:")
        for table, fields in {
            "runs": "run_id,thread_id,status,requested_at,completed_at,payload_json",
            "run_attempts": "attempt_id,run_id,attempt_ordinal",
            "provider_turns": "provider_turn_id,run_attempt_id,provider_thread_id,payload_json",
            "provider_threads": "provider_thread_id,payload_json",
            "subagents": "subagent_id,run_id,child_thread_id,status,payload_json",
            "messages": "run_id,role,payload_json",
        }.items():
            self.db.execute(f"CREATE TABLE orchestration_v2_projection_{table} ({fields})")
        self.add("main", "parent", 100)

    def add(self, run, thread, n, status="complete"):
        self.db.execute("INSERT INTO orchestration_v2_projection_runs VALUES (?,?,?,?,'2026-12-15T02:01:00Z','{}')",
                        (run, thread, "interrupted" if status == "partial" else "completed", "2026-12-15T02:00:00Z"))
        self.turn(run, n, status, 1)

    def turn(self, run, n, status, number):
        attempt = run + str(number)
        self.db.execute("INSERT INTO orchestration_v2_projection_run_attempts VALUES (?,?,?)", (attempt, run, number))
        payload = {"model": "same", "tokenUsage": {"usedTokens": 9999},
                   "turnTokenUsage": {"usageStatus": status, "usageScope": "main_agent",
                                      "inputTokens": n, "outputTokens": 5, "cachedInputTokens": 3}}
        self.db.execute("INSERT INTO orchestration_v2_projection_provider_turns VALUES (?,?,NULL,?)",
                        (attempt, attempt, json.dumps(payload)))

    def test_children_retry_and_dedupe(self):
        for run in ("alpha", "beta"):
            self.db.execute("INSERT INTO orchestration_v2_projection_subagents VALUES (?, 'main', ?, 'completed','{}')", (run, run))
            self.add(run, run, 20, "partial" if run == "beta" else "complete")
        self.turn("alpha", 10, "complete", 2)
        rows = collect(self.db, ["main","main","alpha"])
        self.assertEqual(4, len(rows))
        self.assertEqual(3, len({r["unit"] for r in rows}))
        self.assertEqual(170, summarize(rows)["actual"])
        self.assertEqual(12, summarize(rows)["cached"])
        self.assertEqual(1, summarize(rows)["partial"])
        result = report(self.db, "demo", ["alpha", "main", "main"])
        self.assertEqual(2, result["subtasks"])
        self.assertEqual(105, result["by_unit"]["主线"]["actual"])
        self.assertEqual(170, result["by_model"]["same"]["actual"])
        self.assertIsNone(result["fixes"])
        ids = [key for key in result["by_unit"] if key != "主线"]
        named = report(self.db, "demo", ["main"], labels=dict(zip(ids, ["整改 R1","复核 R1"])))
        self.assertEqual(1, named["fixes"])
        self.assertEqual([25,40], sorted(named["by_unit"][i]["actual"] for i in ids))

    def test_shared_scope_is_not_main_agent(self):
        self.db.execute("UPDATE orchestration_v2_projection_provider_turns SET payload_json=json_set(payload_json,'$.turnTokenUsage.usageScope','all_agents')")
        self.assertIsNone(report(self.db, "demo", ["main"])["total"]["actual"])

    def test_unknown_retry_not_estimated_twice(self):
        self.add("new", "other", None, "unavailable")
        self.turn("new", None, "unavailable", 2)
        self.db.execute("INSERT INTO orchestration_v2_projection_messages VALUES ('new','user','{\"text\":\"hello\"}')")
        result = report(self.db, "demo", ["new"])
        self.assertIsNone(result["total"]["estimated"])
        self.assertEqual(2, result["total"]["unknown"])

    def test_unknown_and_estimate(self):
        self.add("new", "other", None, "unavailable")
        rows = collect(self.db, ["new"])
        self.assertIsNone(summarize(rows)["actual"])
        self.assertEqual(1, summarize(rows)["unknown"])
        for role in ("user","assistant"):
            self.db.execute("INSERT INTO orchestration_v2_projection_messages VALUES ('new',?,?)", (role, '{"text":"示例"}'))
        rows = collect(self.db, ["main","new"])
        self.assertEqual(105, summarize(rows)["actual"])
        self.assertEqual(2 * estimate("示例"), summarize(rows)["estimated"])
        self.assertNotIn("示例", str(rows))

    def test_missing_child(self):
        self.db.execute("INSERT INTO orchestration_v2_projection_subagents VALUES ('lost','main',NULL,'failed','{}')")
        self.assertEqual(1, summarize(collect(self.db, ["main"]))["unknown"])

    def test_date_filter(self):
        self.assertFalse(collect(self.db, ["main"], "2026-12-16"))
        self.assertTrue(collect(self.db, ["main"], "2026-12-15", "2026-12-15"))

    def test_log_turn_and_duplicates(self):
        start = {"type":"task_started","turn_id":"one"}
        info = {"type":"token_count","info":{"total_token_usage":{"total_tokens":105},
                "last_token_usage":{"input_tokens":100,"output_tokens":5,"cached_input_tokens":90}}}
        lines = [json.dumps({"type":"event_msg","payload":p}) for p in
                 (start,info,info,dict(start,turn_id="two"),info)]
        self.assertEqual((100,5,90,1), codex_counts(lines, "one"))


if __name__ == "__main__":
    unittest.main()
