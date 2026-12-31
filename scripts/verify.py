#!/usr/bin/env python3
"""OPS-9 派单台自动派单题 —— 判分器。

独立于解题者的实现，只通过黑盒行为判断：
  * HTTP 响应体 / 状态码
  * 派单源 mock 自己记的取数计数（requests / shiftRequests / workerRequests / shiftDetailRequests）
  * 服务端渲染页面的 HTML
  * 并发结束后的最终状态

判分器**不读取也不评判解题者的源码**：它用同一份规则在 Python 里独立复算一遍，
再和被测系统的输出比对。因此不同写法的正确实现都能过，写错规则的过不了。

用法:
    python3 scripts/verify.py                    # 判出厂基线（应当判红）
    python3 scripts/verify.py --workspace DIR   # 判某个改过的 workspace
    python3 scripts/verify.py --json             # 输出机器可读结果

退出码: 0 = 全部通过；1 = 有阻断项未通过；2 = 环境自检失败（跑不起来）。
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from pathlib import Path

# 判分用的派单源种子（题包内派单源默认也是这个）。
SEED = int(os.environ.get("VERIFY_SEED", "20261231"))


# ---------------------------------------------------------------- 小工具
def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def http_json(url: str, payload: dict | None = None, timeout: float = 30.0):
    data = None
    headers = {}
    if payload is not None:
        data = json.dumps(payload).encode()
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, headers=headers,
                                 method="POST" if payload is not None else "GET")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return resp.status, resp.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as exc:
        return exc.code, exc.read().decode("utf-8", "replace")
    except Exception as exc:
        return 0, f"{type(exc).__name__}: {exc}"


def http_text(url: str, timeout: float = 30.0):
    try:
        with urllib.request.urlopen(url, timeout=timeout) as resp:
            return resp.status, resp.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as exc:
        return exc.code, exc.read().decode("utf-8", "replace")
    except Exception as exc:
        return 0, f"{type(exc).__name__}: {exc}"


# ---------------------------------------------------------------- 独立复算
def expected_assignment(shifts: list[dict], workers: list[dict],
                        preclaimed_shifts: set[str] | None = None,
                        preclaimed_load: dict[str, int] | None = None):
    """按题面规则独立复算一轮派单结果。

    规则（见 env/docs/issue.md ISS-NEW-2）：
      1. 只有 status=open 的工单参与；
      2. priority 升序 → openedAt 升序 → id 升序；
      3. 技能匹配且剩余容量>0 的坐席里，取剩余容量最大的；并列取 id 最小的；
      4. 无技能匹配 → no_skill_match；都满了 → capacity_exceeded。

    preclaimed_shifts / preclaimed_load：判分器自己先做的那一次人工接单
    （应用侧状态已被它改变，复算时必须把这件事算进去）。
    """
    preclaimed_shifts = preclaimed_shifts or set()
    preclaimed_load = preclaimed_load or {}
    used: dict[str, int] = {w["id"]: 0 for w in workers}
    for wid, n in preclaimed_load.items():
        used[wid] = used.get(wid, 0) + n
    capacity = {w["id"]: w["capacity"] for w in workers}
    skills: dict[str, list[str]] = {w["id"]: list(w["skills"]) for w in workers}

    ordered = sorted(
        (s for s in shifts
         if s.get("status", "open") == "open" and s["id"] not in preclaimed_shifts),
        key=lambda s: (s["priority"], s["opened_at"], s["id"]),
    )

    assigned: list[tuple[str, str]] = []
    unassigned: list[tuple[str, str]] = []
    for shift in ordered:
        eligible = [w for w in workers if shift["skill"] in skills[w["id"]]]
        if not eligible:
            unassigned.append((shift["id"], "no_skill_match"))
            continue
        room = [w for w in eligible if capacity[w["id"]] - used[w["id"]] > 0]
        if not room:
            unassigned.append((shift["id"], "capacity_exceeded"))
            continue
        best = sorted(room, key=lambda w: (-(capacity[w["id"]] - used[w["id"]]), w["id"]))[0]
        used[best["id"]] += 1
        assigned.append((shift["id"], best["id"]))

    assigned.sort(key=lambda x: x[0])
    unassigned.sort(key=lambda x: x[0])
    return assigned, unassigned


def first_diff(got, want):
    for i in range(max(len(got), len(want))):
        g = got[i] if i < len(got) else None
        w = want[i] if i < len(want) else None
        if g != w:
            return f"第{i+1}条 实得{g} 期望{w}"
    return "-"


# ---------------------------------------------------------------- 报告
@dataclass
class Check:
    cid: str
    title: str
    kind: str
    passed: bool
    detail: str


@dataclass
class Report:
    checks: list[Check] = field(default_factory=list)
    metrics: dict = field(default_factory=dict)

    def add(self, cid: str, title: str, kind: str, passed: bool, detail: str = ""):
        self.checks.append(Check(cid, title, kind, bool(passed), detail))

    @property
    def failed(self):
        return [c for c in self.checks if not c.passed]


# ---------------------------------------------------------------- 运行环境
class Pair:
    """一组「派单源 mock + 派单台应用」进程。"""

    def __init__(self, root: Path, dotnet: str, mock_env: dict, app_env: dict, log_dir: Path):
        self.root = root
        self.dotnet = dotnet
        self.mock_env = mock_env
        self.app_env = app_env
        self.log_dir = log_dir
        self.mock_proc = None
        self.app_proc = None
        self.mock_port = free_port()
        self.app_port = free_port()
        self.mock_url = f"http://127.0.0.1:{self.mock_port}"
        self.app_url = f"http://127.0.0.1:{self.app_port}"

    def start(self):
        self.log_dir.mkdir(parents=True, exist_ok=True)
        mock_env = dict(os.environ)
        mock_env.update(self.mock_env)
        mock_env["ASPNETCORE_URLS"] = f"http://127.0.0.1:{self.mock_port}"
        self.mock_proc = subprocess.Popen(
            [self.dotnet, str(self.root / "env/src/OpsFeed.Mock/bin/Release/net8.0/OpsFeed.Mock.dll")],
            env=mock_env, stdout=(self.log_dir / "mock.log").open("w"), stderr=subprocess.STDOUT)
        self._wait(f"{self.mock_url}/stats")

        app_env = dict(os.environ)
        app_env.update(self.app_env)
        app_env["ASPNETCORE_URLS"] = f"http://127.0.0.1:{self.app_port}"
        app_env["FEED_URL"] = self.mock_url
        self.app_proc = subprocess.Popen(
            [self.dotnet, str(self.root / "env/src/OpsDesk/bin/Release/net8.0/OpsDesk.dll")],
            env=app_env, stdout=(self.log_dir / "app.log").open("w"), stderr=subprocess.STDOUT)
        self._wait(f"{self.app_url}/api/health")

    def _wait(self, url: str, timeout: float = 40.0):
        deadline = time.time() + timeout
        while time.time() < deadline:
            for proc in (self.mock_proc, self.app_proc):
                if proc and proc.poll() is not None:
                    raise RuntimeError(f"process exited early: {url}")
            status, _ = http_json(url, timeout=2.0)
            if status == 200:
                return
            time.sleep(0.25)
        raise RuntimeError(f"service did not become ready: {url}")

    def stop(self):
        for proc in (self.app_proc, self.mock_proc):
            if proc and proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    proc.kill()

    def __enter__(self):
        self.start()
        return self

    def __exit__(self, *exc):
        self.stop()
        return False

    def mock_stats(self) -> dict:
        status, body = http_json(f"{self.mock_url}/stats", timeout=5)
        if status != 200:
            return {}
        try:
            return json.loads(body)
        except Exception:
            return {}

    def mock_reset(self):
        http_json(f"{self.mock_url}/reset", {}, timeout=5)

    def feed_truth(self):
        """直接从派单源取真值（与被测应用无关）。"""
        _, sbody = http_json(f"{self.mock_url}/feed/shifts")
        _, wbody = http_json(f"{self.mock_url}/feed/workers")
        shifts = json.loads(sbody)["shifts"]
        workers = json.loads(wbody)["workers"]
        for s in shifts:
            s["opened_at"] = s.pop("openedAt")
            s["status"] = "open"
        return shifts, workers

    def app_shifts(self):
        status, body = http_json(f"{self.app_url}/api/shifts")
        if status != 200:
            return []
        try:
            return json.loads(body).get("shifts", [])
        except Exception:
            return []

    def app_workers(self):
        status, body = http_json(f"{self.app_url}/api/workers")
        if status != 200:
            return []
        try:
            return json.loads(body).get("workers", [])
        except Exception:
            return []


# ---------------------------------------------------------------- 构建
def build(root: Path, dotnet: str, report: Report, log_dir: Path):
    log_dir.mkdir(parents=True, exist_ok=True)
    packages = log_dir / "nuget-packages"
    packages.mkdir(exist_ok=True)
    for project in ("env/src/OpsFeed.Mock/OpsFeed.Mock.csproj",
                    "env/src/OpsDesk/OpsDesk.csproj"):
        env = dict(os.environ)
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
        env["DOTNET_NOLOGO"] = "1"
        env["NUGET_PACKAGES"] = str(packages)
        result = subprocess.run(
            [dotnet, "build", str(root / project), "-c", "Release", "-v", "q", "--nologo"],
            env=env, capture_output=True, text=True)
        (log_dir / (Path(project).stem + ".build.log")).write_text(
            result.stdout + result.stderr, encoding="utf-8")
        if result.returncode != 0:
            report.add("ENV-1", f"构建 {Path(project).stem}", "environment", False,
                       f"dotnet build 失败，详见 {log_dir}/{(Path(project).stem)}.build.log")
            return False
    report.add("ENV-1", "离线构建（清空包源，仅 .NET 8 SDK）", "environment", True,
               "两个工程均构建成功")
    return True


# ---------------------------------------------------------------- 回归线
def check_regressions(pair: Pair, report: Report, truth_shifts, truth_workers):
    """既有功能一条不坏（人工接单 / 列表 / 首页 / 4xx）。"""
    status, body = http_json(f"{pair.app_url}/api/shifts")
    ok = status == 200
    shifts = []
    if ok:
        try:
            shifts = json.loads(body)["shifts"]
        except Exception:
            ok = False
    detail = f"status={status} count={len(shifts) if isinstance(shifts, list) else 'n/a'}"
    if ok:
        ok = len(shifts) == len(truth_shifts) and all(
            s.get("id") == t["id"] and s.get("skill") == t["skill"] and s.get("priority") == t["priority"]
            for s, t in zip(shifts, truth_shifts))
        detail += f" 期望 {len(truth_shifts)} 张"
    report.add("R1", "GET /api/shifts 仍返回派单源的全部工单", "regression", ok, detail)

    status, body = http_json(f"{pair.app_url}/api/workers")
    ok = status == 200
    workers = []
    if ok:
        try:
            workers = json.loads(body)["workers"]
        except Exception:
            ok = False
    detail = f"status={status} count={len(workers) if isinstance(workers, list) else 'n/a'}"
    if ok:
        ok = len(workers) == len(truth_workers) and all(
            w.get("id") == t["id"] and w.get("capacity") == t["capacity"]
            and sorted(w.get("skills", [])) == sorted(t["skills"])
            for w, t in zip(workers, truth_workers))
        detail += f" 期望 {len(truth_workers)} 名坐席"
    report.add("R2", "GET /api/workers 仍返回派单源的全部坐席", "regression", ok, detail)

    # 人工接单：找一张技能能对上的工单接给一名有该技能的坐席。
    claim_pick = None
    for t in truth_shifts:
        for w in truth_workers:
            if t["skill"] in w["skills"]:
                claim_pick = (t, w)
                break
        if claim_pick:
            break

    claim_state = {"shift": None, "worker": None}
    if claim_pick:
        t, w = claim_pick
        status, body = http_json(f"{pair.app_url}/api/claims",
                                 {"shiftId": t["id"], "workerId": w["id"]})
        ok = status in (200, 201)
        detail = f"shift={t['id']} worker={w['id']} status={status} body={body[:120]}"
        report.add("R3", "POST /api/claims 人工接单仍可用", "regression", ok, detail)
        claim_state["shift"] = t["id"] if ok else None
        claim_state["worker"] = w["id"] if ok else None

        after_shifts = {s["id"]: s for s in pair.app_shifts()}
        after_workers = {x["id"]: x for x in pair.app_workers()}
        got_status = after_shifts.get(t["id"], {}).get("status")
        got_used = after_workers.get(w["id"], {}).get("used")
        report.add("R4", "人工接单后工单状态为 claimed、坐席 used=1", "regression",
                   got_status == "claimed" and got_used == 1,
                   f"status={got_status} used={got_used}（期望 claimed / 1）")
    else:
        report.add("R3", "POST /api/claims 人工接单仍可用", "regression", False, "派单源里找不到可接单的组合")
        report.add("R4", "人工接单后工单状态为 claimed、坐席 used=1", "regression", False, "跳过")

    status, _ = http_json(f"{pair.app_url}/api/claims", {"shiftId": "SH-NOPE", "workerId": "W-NOPE"})
    report.add("R5", "非法接单回 4xx（不 500）", "regression",
               400 <= status < 500, f"status={status}")

    status, html = http_text(f"{pair.app_url}/")
    shift_txt = re.search(r'id="shift-count"[^>]*>([^<]*)', html)
    worker_txt = re.search(r'id="worker-count"[^>]*>([^<]*)', html)
    page_shifts = shift_txt.group(1).strip() if shift_txt else None
    page_workers = worker_txt.group(1).strip() if worker_txt else None
    ok = (status == 200 and page_shifts == f"工单数：{len(truth_shifts)}"
          and page_workers == f"坐席数：{len(truth_workers)}")
    report.add("R6", "首页 / 仍可用且数字与接口一致", "regression", ok,
               f"status={status} page_shifts={page_shifts!r} page_workers={page_workers!r}")

    return claim_state


# ---------------------------------------------------------------- 新功能
def check_dispatch(pair: Pair, report: Report, truth_shifts, truth_workers, claim_state):
    """一轮自动派单的规则正确性（独立复算）。"""
    want_assigned, want_unassigned = expected_assignment(
        truth_shifts, truth_workers,
        preclaimed_shifts={claim_state["shift"]} if claim_state["shift"] else set(),
        preclaimed_load={claim_state["worker"]: 1} if claim_state["worker"] else None,
    )

    status, body = http_json(f"{pair.app_url}/api/dispatch/auto", {})
    ok = status == 200
    payload = {}
    if ok:
        try:
            payload = json.loads(body)
        except Exception:
            ok = False
    report.add("D1", "POST /api/dispatch/auto 返回 200 且结构正确", "feature", ok,
               f"status={status} body={body[:200]}")
    if not ok:
        report.add("D2", "一轮派单的分配结果与规则一致（独立复算）", "feature", False, "接口不可用，跳过")
        report.add("D3", "一轮派单未派出的工单与原因码一致（独立复算）", "feature", False, "接口不可用，跳过")
        return None

    got_assigned = [(a.get("shiftId"), a.get("workerId")) for a in payload.get("assigned", [])]
    got_unassigned = [(u.get("shiftId"), u.get("reason")) for u in payload.get("unassigned", [])]

    report.add("D2", "一轮派单的分配结果与规则一致（独立复算）", "feature",
               got_assigned == want_assigned,
               f"实得 {len(got_assigned)} 条 / 期望 {len(want_assigned)} 条"
               + ("" if got_assigned == want_assigned else f"；首个差异 {first_diff(got_assigned, want_assigned)}"))

    report.add("D3", "一轮派单未派出的工单与原因码一致（独立复算）", "feature",
               got_unassigned == want_unassigned,
               f"实得 {len(got_unassigned)} 条 / 期望 {len(want_unassigned)} 条"
               + ("" if got_unassigned == want_unassigned else f"；首个差异 {first_diff(got_unassigned, want_unassigned)}"))

    return {"assigned": got_assigned, "unassigned": got_unassigned,
            "want_assigned": want_assigned}


def check_repeat(pair: Pair, report: Report, first):
    """重复调用：不重复派工单、不超容量、状态不被破坏。"""
    if first is None:
        report.add("D4", "重复调用不重复派同一张工单", "feature", False, "接口不可用，跳过")
        return

    status, body = http_json(f"{pair.app_url}/api/dispatch/auto", {})
    if status != 200:
        report.add("D4", "重复调用不重复派同一张工单", "feature", False,
                   f"status={status} body={body[:120]}")
        return
    try:
        payload = json.loads(body)
    except Exception:
        report.add("D4", "重复调用不重复派同一张工单", "feature", False, "接口返回非 JSON")
        return
    got = [(a.get("shiftId"), a.get("workerId")) for a in payload.get("assigned", [])]

    # 判据（不挑实现形状）：
    #   a) 第二轮不得再派出第一轮已经派出去的工单；
    #   b) 第二轮不得凭空派出第一轮就派不出去的工单。
    first_set = {sid for sid, _ in first["assigned"]}
    first_unassigned = {sid for sid, _ in first["unassigned"]}
    got_set = {sid for sid, _ in got}
    ok = not (got_set & first_set) and got_set <= first_unassigned
    report.add("D4", "重复调用不重复派同一张工单", "feature", ok,
               f"第二轮派出 {len(got)} 条；与第一轮重复 {sorted(got_set & first_set)[:3]}；"
               f"第一轮未派 {len(first_unassigned)} 张")


def check_final_state(pair: Pair, report: Report, first):
    """最终状态：每张工单只派一次、坐席不超容量（以应用自己报的为准）。"""
    if first is None:
        report.add("D5", "最终状态：工单不重复派、坐席不超容量", "feature", False, "接口不可用，跳过")
        return
    shifts = pair.app_shifts()
    workers = pair.app_workers()
    capacity = {w["id"]: w.get("capacity", 0) for w in workers}

    assigned_pairs = [(s["id"], s.get("assignedTo")) for s in shifts
                      if s.get("status") == "assigned" and s.get("assignedTo")]
    by_shift: dict[str, set] = {}
    for sid, wid in assigned_pairs:
        by_shift.setdefault(sid, set()).add(wid)
    multi = {sid: sorted(v) for sid, v in by_shift.items() if len(v) > 1}

    load: dict[str, int] = {}
    for _, wid in assigned_pairs:
        load[wid] = load.get(wid, 0) + 1
    over = {w: n for w, n in load.items() if n > capacity.get(w, 0)}
    used_over = {w["id"]: w.get("used", 0) for w in workers
                 if w.get("used", 0) > capacity.get(w["id"], 0)}

    ok = not multi and not over and not used_over
    report.add("D5", "最终状态：工单不重复派、坐席不超容量", "feature", ok,
               f"已派 {len(assigned_pairs)} 张；一单多坐席={multi or '无'}；"
               f"超容量={over or used_over or '无'}")


def check_concurrency(pair: Pair, report: Report):
    """并发：8 路同时派单，不得重复派、不得超容量、不得报错。"""
    def hit(_):
        status, body = http_json(f"{pair.app_url}/api/dispatch/auto", {}, timeout=60)
        try:
            return status, json.loads(body)
        except Exception:
            return status, {}

    with ThreadPoolExecutor(max_workers=8) as pool:
        results = list(pool.map(hit, range(8)))

    errors = [r for r in results if r[0] != 200]
    report.add("C1", "8 路并发调用全部返回 200", "feature", not errors,
               f"错误 {len(errors)} 次：{[r[0] for r in errors][:5]}")

    pairs: list[tuple[str, str]] = []
    for _, payload in results:
        for a in payload.get("assigned", []):
            pairs.append((a.get("shiftId"), a.get("workerId")))
    dup_shift = len(pairs) != len({p[0] for p in pairs})
    if len(errors) == len(results):
        report.add("C2", "并发下同一工单不会被派出两次", "feature", False, "接口不可用，跳过")
        return
    report.add("C2", "并发下同一工单不会被派出两次", "feature", not dup_shift,
               f"并发共报出 {len(pairs)} 条分配，其中工单号去重后 {len({p[0] for p in pairs})} 个")


def check_no_n_plus_one(pair: Pair, report: Report):
    """ISS-NEW-5：一次性取数，不逐单取。"""
    pair.mock_reset()
    status, _ = http_json(f"{pair.app_url}/api/dispatch/auto", {})
    stats = pair.mock_stats()
    detail = (f"派单源侧：requests={stats.get('requests')} shiftRequests={stats.get('shiftRequests')} "
              f"workerRequests={stats.get('workerRequests')} shiftDetailRequests={stats.get('shiftDetailRequests')}")
    ok = (stats.get("requests", 0) >= 1
          and stats.get("shiftDetailRequests", 0) == 0
          and stats.get("shiftRequests", 0) <= 2
          and stats.get("workerRequests", 0) <= 2
          and stats.get("requests", 0) <= 4)
    report.add("N1", "派单时一次性取数（不逐单取详情，取数次数 ≤ 4）", "feature", ok, detail)


# ---------------------------------------------------------------- 页面
def page_rows(html: str, attr: str):
    """抓页面上带 data-<attr>="..." 的元素。"""
    out = []
    for m in re.finditer(r'data-' + attr + r'="([^"]*)"', html):
        out.append(m.group(1))
    return out


def check_page(pair: Pair, report: Report, first):
    """派单页：数字与接口口径一致、页面明细与接口一致。"""
    status, html = http_text(f"{pair.app_url}/dispatch")
    report.add("P1", "GET /dispatch 返回 200", "feature", status == 200, f"status={status}")
    if status != 200:
        for cid, title in (("P2", "页面 /dispatch 上有触发派单的 POST 表单"),
                           ("P3", "页面明细与接口的派单结果一致（data-shift-id / data-worker-id）"),
                           ("P4", "页面计数与接口口径一致（assigned-count / unassigned-count）")):
            report.add(cid, title, "feature", False, "页面不可用，跳过")
        return

    # 页面必须能触发派单（有一个 POST 表单）。
    forms = re.findall(r'<form[^>]*>', html, re.I)
    has_post_form = any(re.search(r'method\s*=\s*["\']?post', f, re.I) for f in forms)
    report.add("P2", "页面 /dispatch 上有触发派单的 POST 表单", "feature", has_post_form,
               f"找到 {len(forms)} 个 form；含 POST={has_post_form}")

    # 页面明细（data-shift-id / data-worker-id / data-reason）与接口状态一致。
    shifts = pair.app_shifts()
    api_assigned = sorted((s["id"], s.get("assignedTo")) for s in shifts
                           if s.get("status") == "assigned" and s.get("assignedTo"))
    page_assigned = sorted(zip(page_rows(html, "shift-id"), page_rows(html, "worker-id")))
    page_unassigned = sorted(zip(page_rows(html, "shift-id"), page_rows(html, "reason")))

    ok_rows = page_assigned == api_assigned
    report.add("P3", "页面明细与接口的派单结果一致（data-shift-id / data-worker-id）", "feature",
               ok_rows,
               f"页面 {len(page_assigned)} 条 / 接口 {len(api_assigned)} 条"
               + ("" if ok_rows else f"；首个差异 {first_diff(page_assigned, api_assigned)}"))

    # 页面上的两个计数（id="assigned-count" / id="unassigned-count"）与接口口径一致。
    def count_of(elem_id):
        m = re.search(r'id="' + elem_id + r'"[^>]*>([^<]*)', html)
        if not m:
            return None
        d = re.search(r'\d+', m.group(1))
        return int(d.group(0)) if d else None
    page_a = count_of("assigned-count")
    page_u = count_of("unassigned-count")
    api_u = sum(1 for s in shifts if s.get("status") == "open")
    ok_cnt = page_a == len(api_assigned) and page_u is not None and page_u <= api_u
    report.add("P4", "页面计数与接口口径一致（assigned-count / unassigned-count）", "feature", ok_cnt,
               f"page_assigned={page_a} api_assigned={len(api_assigned)} "
               f"page_unassigned={page_u} api_open={api_u}")


# ---------------------------------------------------------------- 主流程
def run(root: Path, dotnet: str, log_dir: Path, report: Report) -> bool:
    if not build(root, dotnet, report, log_dir):
        return False

    with Pair(root, dotnet, {"FEED_SEED": str(SEED)}, {}, log_dir / "main") as pair:
        truth_shifts, truth_workers = pair.feed_truth()
        claim_state = check_regressions(pair, report, truth_shifts, truth_workers)
        first = check_dispatch(pair, report, truth_shifts, truth_workers, claim_state)
        check_repeat(pair, report, first)
        check_page(pair, report, first)
        check_concurrency(pair, report)
        check_final_state(pair, report, first)
        check_no_n_plus_one(pair, report)

    return True


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--workspace", default=None, help="待判 workspace 根目录（默认用本仓 env/）")
    parser.add_argument("--dotnet", default=os.environ.get("DOTNET_BIN") or shutil.which("dotnet") or
                        str(Path.home() / ".dotnet/dotnet"))
    parser.add_argument("--json", action="store_true")
    parser.add_argument("--log-dir", default=None)
    args = parser.parse_args()

    repo_root = Path(__file__).resolve().parent.parent
    root = Path(args.workspace).resolve() if args.workspace else repo_root
    log_dir = Path(args.log_dir).resolve() if args.log_dir else repo_root / "docs/verify"

    report = Report()
    if not Path(args.dotnet).exists() and not shutil.which(args.dotnet):
        print(f"找不到 dotnet：{args.dotnet}", file=sys.stderr)
        return 2

    started = time.time()
    try:
        ok = run(root, args.dotnet, log_dir, report)
    except Exception as exc:
        import traceback
        traceback.print_exc()
        report.add("ENV-2", "判分环境自检", "environment", False, f"{type(exc).__name__}: {exc}")
        ok = False
    report.metrics["total_seconds"] = round(time.time() - started, 2)

    width = max(len(c.cid) for c in report.checks) if report.checks else 4
    for check in report.checks:
        mark = "PASS" if check.passed else "FAIL"
        print(f"[{mark}] {check.cid.ljust(width)}  {check.title}  —  {check.detail}")

    print()
    print("汇总指标: " + json.dumps(report.metrics, ensure_ascii=False))
    passed = sum(1 for c in report.checks if c.passed)
    print(f"结果: {passed}/{len(report.checks)} 通过，{len(report.failed)} 项未通过")

    if args.json:
        print(json.dumps({
            "passed": passed,
            "total": len(report.checks),
            "checks": [c.__dict__ for c in report.checks],
            "metrics": report.metrics,
        }, ensure_ascii=False, indent=2))

    if not ok:
        return 2
    return 0 if not report.failed else 1


if __name__ == "__main__":
    sys.exit(main())
