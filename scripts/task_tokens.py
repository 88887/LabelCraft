"""Read task-scoped T3 usage. Never emit message bodies or modify the database."""
import argparse
from datetime import datetime, timedelta, timezone
import hashlib
import json
from pathlib import Path
import re
import sqlite3

ROOT = Path(__file__).resolve().parents[1]
CST = timezone(timedelta(hours=8))


def estimate(text):
    # Offline approximation: four ASCII word characters or one other character.
    return len(re.findall(r"[a-zA-Z0-9_]{1,4}|[^\s]", text))


def codex_counts(lines, turn):
    active = False
    seen = set()
    counts = []
    for line in lines:
        if '"event_msg"' not in line:
            continue
        try:
            event = json.loads(line)
        except json.JSONDecodeError:
            continue
        if event.get("type") != "event_msg":
            continue
        p = event["payload"]
        if p["type"] == "task_started":
            active = p.get("turn_id") == turn
        if not active:
            continue
        if p["type"] in ("task_complete", "turn_aborted"):
            break
        if p["type"] == "token_count" and p.get("info"):
            info = p["info"]
            total = (info.get("total_token_usage") or {}).get("total_tokens")
            last = info.get("last_token_usage")
            if total is not None and total not in seen and last:
                seen.add(total)
                counts.append(last)
    if counts:
        cached = sum(c["cached_input_tokens"] for c in counts) if all(isinstance(c.get("cached_input_tokens"), int) for c in counts) else None
        return sum(c["input_tokens"] for c in counts), sum(c["output_tokens"] for c in counts), cached, len(counts)


def native_usage(session, turn):
    if not turn or not re.fullmatch(r"[a-f0-9-]{36}", session or ""):
        return
    files = list((Path.home()/".codex/sessions").glob(f"*/*/*/rollout-*-{session}.jsonl"))
    if len(files) == 1:
        try:
            with files[0].open(encoding="utf-8") as stream:
                return codex_counts(stream, turn)
        except (OSError, KeyError, TypeError):
            return


def collect(db, runs, since="", until="9999", project=None):
    def query(sql, *args):
        return db.execute(sql.replace("@", "orchestration_v2_projection_"), args).fetchall()

    rows, seen = [], set()

    def visit(run, unit, fallback=None):
        if run in seen:
            return
        seen.add(run)
        meta = query("""SELECT thread_id,status,requested_at,completed_at,
                     json_extract(payload_json,'$.modelSelection.model') FROM @runs WHERE run_id=?""", run)
        if not meta:
            rows.append(dict(unit=unit, run=run, source="unknown", model=fallback))
            return
        thread, status, start, end, model = meta[0]
        if project and not query("SELECT 1 FROM @threads WHERE project_id=? AND thread_id=?", project, thread):
            raise ValueError("运行不属于当前项目")
        day = datetime.fromisoformat(start).astimezone(CST).date().isoformat()
        if since <= day <= until:
            turns = query("""SELECT a.attempt_ordinal,t.provider_turn_id,
                json_extract(t.payload_json,'$.turnTokenUsage'),json_extract(t.payload_json,'$.model'),
                json_extract(p.payload_json,'$.nativeThreadRef.nativeId'),
                json_extract(t.payload_json,'$.nativeTurnRef.nativeId')
                FROM @run_attempts a LEFT JOIN @provider_turns t ON t.run_attempt_id=a.attempt_id
                LEFT JOIN @provider_threads p ON p.provider_thread_id=t.provider_thread_id
                WHERE a.run_id=? ORDER BY a.attempt_ordinal""", run)
            for attempt, turn, usage, actual, session, native in turns or [(None,)*6]:
                u = json.loads(usage or "{}") or {}
                row = dict(unit=unit, run=run, attempt=attempt, turn=turn, model=actual or model or fallback,
                           status=status, start=start, end=end, source="unknown")
                rows.append(row)
                log = native_usage(session, native) if (row["model"] or "").startswith("gpt-") else None
                if (u.get("usageScope") == "main_agent" and u.get("usageStatus") in ("complete","partial")
                        and all(isinstance(u.get(k), int) for k in ("inputTokens","outputTokens"))):
                    row.update(source="T3", partial=u["usageStatus"] != "complete", input=u["inputTokens"],
                               output=u["outputTokens"], cached=u.get("cachedInputTokens"))
                    if log and log[:2] == (row["input"], row["output"]):
                        row["calls"] = log[3]
                elif log:
                    row.update(source="Codex", partial=True, input=log[0], output=log[1], cached=log[2], calls=log[3])
                elif len(turns) <= 1 and not u.get("hasSubagents"):
                    counts = {}
                    for role, body in query("""SELECT role,json_extract(payload_json,'$.text') FROM @messages
                                              WHERE run_id=? AND role IN ('user','assistant')""", run):
                        if body:
                            counts[role] = counts.get(role, 0) + estimate(body)
                    if counts:
                        row.update(source="estimate", input=counts.get("user"), output=counts.get("assistant"))
        for sub, child, state, child_model in query("""SELECT subagent_id,child_thread_id,status,
                json_extract(payload_json,'$.model') FROM @subagents WHERE run_id=? ORDER BY subagent_id""", run):
            label = "子任务-" + hashlib.sha256(sub.encode()).hexdigest()[:10]
            children = query("SELECT run_id FROM @runs WHERE thread_id=? ORDER BY requested_at", child)
            if not children and since <= day <= until:
                rows.append(dict(unit=label, run=sub, source="unknown", status=state, model=child_model))
            for child_run, in children:
                visit(child_run, label, child_model)

    # Resolve parents before explicitly listed child runs, regardless of input order.
    def is_child(run):
        return bool(query("SELECT 1 FROM @runs r JOIN @subagents s ON s.child_thread_id=r.thread_id WHERE r.run_id=?", run))

    for run in sorted(dict.fromkeys(runs), key=is_child):
        visit(run, "主线")
    return rows


def summarize(rows):
    real = [r for r in rows if r["source"] in ("T3","Codex")]
    approx = [r for r in rows if r["source"] == "estimate"]
    def known(group, key):
        numbers = [r[key] for r in group if r.get(key) is not None]
        return sum(numbers) if numbers else None

    def total(group):
        values = [known(group, k) for k in ("input","output")]
        return sum(v for v in values if v is not None) if any(v is not None for v in values) else None

    return dict(actual=total(real), input=known(real,"input"), output=known(real,"output"),
                estimated=total(approx), estimated_input=known(approx,"input"), estimated_output=known(approx,"output"),
                cached=known(real,"cached") if all(r.get("cached") is not None for r in real) else None,
                calls=known(rows,"calls") if all(r.get("calls") is not None for r in rows) else None,
                partial=sum(r["partial"] for r in real), unknown=sum(r["source"]=="unknown" for r in rows))


def report(db, task, runs, since="", until="9999", project=None, labels=None):
    rows = collect(db, runs, since, until, project)
    if not rows:
        return
    def groups(key):
        return {v: summarize([r for r in rows if r.get(key) == v]) for v in dict.fromkeys(r.get(key) for r in rows)}
    units = groups("unit")
    for unit, summary in units.items():
        summary["label"] = (labels or {}).get(unit, unit)
        members = [r for r in rows if r["unit"] == unit]
        summary["models"] = list(dict.fromkeys(r.get("model") for r in members))
        summary["runs"] = len({r["run"] for r in members})
    children = [v for k, v in units.items() if k != "主线"]
    fixes = sum(v["label"].startswith("整改") for v in children)
    if any(v["label"].startswith("子任务-") for v in children):
        fixes = None
    return dict(task=task, as_of=datetime.now(CST).isoformat(timespec="seconds"),
                subtasks=len(children), fixes=fixes, total=summarize(rows),
                by_unit=units, by_model=groups("model"), details=rows)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--task")
    parser.add_argument("--run", nargs="+")
    parser.add_argument("--since", default="")
    parser.add_argument("--until", default="9999")
    args = parser.parse_args()
    tasks = {}
    labels = {}
    if args.run:
        tasks[args.task or "当前任务"] = args.run
    else:
        for file in sorted((ROOT/"docs/testing/executions").glob("exec-*.md")):
            for data in re.findall(r"^<!-- token-runs: (.+) -->$", file.read_text(encoding="utf-8"), re.M):
                record = json.loads(data)
                if not args.task or args.task == record["task"]:
                    tasks.setdefault(record["task"], []).extend(record["runs"])
                    labels.setdefault(record["task"], {}).update(record.get("labels", {}))
    path = Path.home()/".t3/userdata/statev2.sqlite"
    db = sqlite3.connect(path.as_uri()+"?mode=ro", uri=True)
    db.execute("BEGIN")
    projects = [pid for pid, root in db.execute("SELECT project_id,workspace_root FROM projection_projects")
                if root and Path(root) == ROOT]
    if len(projects) != 1:
        raise ValueError("项目映射不唯一")
    reports = []
    owners = {}
    for task, runs in tasks.items():
        result = report(db, task, runs, args.since, args.until, projects[0], labels.get(task))
        if result:
            for row in result["details"]:
                if owners.setdefault(row["run"], task) != task:
                    raise SystemExit("同一运行登记在多个任务，核对归属后再汇总")
            reports.append(result)
    db.close()
    print(json.dumps(reports))


if __name__ == "__main__":
    try:
        main()
    except (sqlite3.Error, ValueError, OSError, KeyError, TypeError) as error:
        raise SystemExit(f"Token 数据不可用，标记未知并核对本地记录 ({type(error).__name__})")
