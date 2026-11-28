"""§706：真机 GUI 走查（agent-desktop CLI，UIA 后端）。

取代早先用 pywinauto 的 `gui_uia_walkthrough.py`：两者底层都是 Windows UI Automation，
但 agent-desktop 给每个控件发**属于本次 snapshot 的 ref**，UI 一变就报 STALE_REF，
不会拿旧引用打到新控件上；输出是 JSON envelope，失败还带 `disposition.retry`。

前置：
  npm install -g agent-desktop        # 或让本脚本用 npx --yes 临时拉起
  agent-desktop status                # Windows 10 1809+，权限应为 granted
  桌面窗口已经起来，provider 指向配好脚本回复的仿真服务。

用法：
  python porting/scripts/gui_uia_walkthrough.py [进程名，默认 Dsh.Desktop.exe]

⚠️ 快照必须**不带 `-i`**：`-i` 只给交互元素，时间线的 Static 文本会被过滤掉，
于是"操作成功但看不到结果"——spike 阶段正是被这一点绊过一次。
"""
from __future__ import annotations

import json
import shutil
import subprocess
import sys
import time
import uuid

APP = sys.argv[1] if len(sys.argv) > 1 else "Dsh.Desktop.exe"


def cli() -> list[str]:
    """优先用已安装的二进制；否则 npx 临时拉起。"""
    binary = shutil.which("agent-desktop")
    if binary:
        return [binary]
    npx = shutil.which("npx")
    if not npx:
        raise RuntimeError("agent-desktop / npx not found on PATH")
    return [npx, "--yes", "agent-desktop"]


def run(*args: str, timeout: int = 120) -> dict:
    process = subprocess.run(
        [*cli(), *args], capture_output=True, text=True, encoding="utf-8", timeout=timeout)
    try:
        envelope = json.loads(process.stdout)
    except json.JSONDecodeError as error:
        raise RuntimeError(f"non-JSON reply: {process.stdout[:400]!r} {process.stderr[:200]!r}") from error
    if not envelope.get("ok"):
        raise RuntimeError(f"agent-desktop {args[0]} failed: {envelope.get('error')}")
    return envelope


def snapshot() -> dict:
    # ⚠️ 不带 -i，也不带 --compact 以外的筛选：要时间线那些 Static 行。
    return run("snapshot", "--app", APP, "--compact")["data"]


def walk(node, target: str):
    """按 native_id 找控件；refs 只属于这一份 snapshot。"""
    if node.get("native_id", {}).get("value") == target:
        return node
    for child in node.get("children", []):
        found = walk(child, target)
        if found is not None:
            return found
    return None


def ref(data: dict, automation_id: str) -> str:
    node = walk(data["tree"], automation_id)
    if node is None or "ref_id" not in node:
        raise RuntimeError(f"control {automation_id} is absent from the snapshot")
    return node["ref_id"]


def field(data: dict, automation_id: str) -> str:
    node = walk(data["tree"], automation_id)
    return (node.get("name") or node.get("value") or "") if node else ""


def visible_texts(data: dict) -> list[str]:
    result: list[str] = []

    def collect(node):
        for key in ("name", "value"):
            value = node.get(key)
            if isinstance(value, str) and value:
                result.append(value)
        for child in node.get("children", []):
            collect(child)

    collect(data["tree"])
    return result


def act(automation_id: str, verb: str, value: str | None = None) -> None:
    """重取快照 + 用本次 ref 动作；ACTION_FAILED 且 retry=safe 时有限重试。

    ⚠️ ref 绑定 snapshot，UI 一动就旧；而"刚点了新项目"那一帧控件常常还在
    offscreen 过渡态。别拿旧 ref 硬打，也别把 retry=safe 的错误当失败。
    """
    for attempt in range(4):
        data = snapshot()
        arguments = [verb, ref(data, automation_id)]
        if value is not None:
            arguments.append(value)
        process = subprocess.run(
            [*cli(), *arguments], capture_output=True, text=True,
            encoding="utf-8", timeout=120)
        try:
            envelope = json.loads(process.stdout)
        except json.JSONDecodeError:
            raise RuntimeError(f"non-JSON reply: {process.stdout[:400]!r}")
        if envelope.get("ok"):
            return
        error = envelope.get("error") or {}
        if error.get("code") != "ACTION_FAILED" or error.get("disposition", {}).get("retry") != "safe":
            raise RuntimeError(f"agent-desktop {verb} failed: {error}")
        time.sleep(0.2 * (attempt + 1))
    raise RuntimeError(f"agent-desktop {verb} stayed unactionable: {automation_id}")


def main() -> int:
    marker = f"你好，agent-{uuid.uuid4().hex[:8]}"

    # 1) 真输入 + 真发送：时间线必须同时有用户那一半和模型那一半（§704）。
    act("Input", "set-value", marker)
    act("SendButton", "click")

    deadline = time.monotonic() + 20
    texts: list[str] = []
    while time.monotonic() < deadline:
        texts = visible_texts(snapshot())
        if any(line == f"你：{marker}" for line in texts) and any(
            line.startswith("模型：") for line in texts
        ):
            break
        time.sleep(0.2)

    assert f"你：{marker}" in texts, f"用户消息没进时间线：{texts[-8:]}"
    assert any(line.startswith("模型：") for line in texts), "模型回复没进时间线"
    print("ok: 发送 → 时间线含用户消息与模型回复")

    # 2) 新建项目 → 改名 → 删除。每个动作前重取 snapshot：ref 不能跨快照复用。
    act("NewProjectButton", "click")
    time.sleep(0.4)
    created = field(snapshot(), "ProjectNameText")
    assert created.startswith("项目：project-"), f"新建项目没有切换：{created}"
    print("ok: 新项目 →", field(snapshot(), "ProjectNameText"))

    act("ProjectNameInput", "set-value", "珠江项目")
    act("RenameProjectButton", "click")
    time.sleep(0.4)
    assert field(snapshot(), "ProjectNameText") == "项目：珠江项目", field(
        snapshot(), "ProjectNameText")
    print("ok: 改名 → 项目：珠江项目")

    act("DeleteProjectButton", "click")
    time.sleep(0.4)
    after_delete = field(snapshot(), "ProjectNameText")
    # 删除后回到活动清单的第一个项目，不一定是新建前的那一个。
    assert after_delete != "项目：珠江项目", f"删掉的项目还在：{after_delete}"
    print("ok: 删除 →", after_delete)

    print("真机 agent-desktop 走查全通")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
