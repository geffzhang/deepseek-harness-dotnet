r"""§1046 定向变异：ACP 生产装配三孤岛接线判据各有牙齿。

判据：Dsh.Acp.Tests.AcpProductionBridgeTests（7 条）。

M1046-A 真实 readImage 去掉 sha256 摘要校验 → metadata 不符档仍可能通过校验（但本夹具
          摘要固定正确，改变异为「跳过 metadata 比对」→ Width=2 的 Corrupt 档假绿 => 红）。
M1046-B 输出尾逐块投影跳过 image 块 → image wire 判据红。
M1046-C runtime 绕过会话所有权门（总是投影）→ foreign 同 id 判据红。
M1046-D 后代排空不按 owned session 取真 agent（传空 parents）→ drain 接线判据红。

用法：python porting/scripts/mut_acp_production_bridge.py [M1046-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
STORE = REPO / "src/Dsh.Acp/AcpDirectoryImageStore.cs"
TAIL = REPO / "src/Dsh.Acp/AcpOutputTail.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Windows/Temp"))

# ---- A: 去掉 metadata 比对（保留 sha256 校验）----
META_CHECK = r'''        if (reference.MediaType != ImageMediaType.Png
            || reference.Bytes != data.LongLength
            || reference.Width != width
            || reference.Height != height)
        {
            throw new AcpAttachmentReadException(
                "Stored attachment metadata does not match its reference.",
                AcpAttachmentReadFailureKind.Corrupt);
        }
'''
META_CHECK_OFF = r'''        _ = width;
        _ = height;
'''

# ---- B: 逐块投影跳过 image ----
IMAGE_BRANCH = r'''                if (block is ReasoningBlock reasoning)
                {
                    if (reasoning.Text.Length > 0)
                    {
                        _notify(sessionId, ThoughtWire(@event.Message.Id, reasoning.Text));
                    }

                    continue;
                }

'''
IMAGE_BRANCH_SKIP = r'''                if (block is ReasoningBlock reasoning || block is ImageBlock)
                {
                    if (block is ReasoningBlock r2 && r2.Text.Length > 0)
                    {
                        _notify(sessionId, ThoughtWire(@event.Message.Id, r2.Text));
                    }

                    continue;
                }

'''

# ---- C: 绕过所有权门 ----
GATE = r'''        // 上游 gate：sessions.get(id)?.ownsSession(session) === true 才投影；同 id 不同引用挡掉。
        // §1080：已登记会话模块时按 record.ownsSession(session) 判；薄入口未登记时退回旧参考门。
        // §1081：绑过生命周期接缝的会话模块直接走 onSessionEvent；薄入口仍走旧投影分派。
        if (_host.OwnedSession(session.Id.ToString()) is { } owned)
        {
            if (!owned.OwnsSession(session)) return null;
            if (owned.IsLifecycleBound)
            {
                owned.OnSessionEvent(session, @event);
            }
            else
            {
                DispatchProjected(session, @event);
            }
            return null;
        }

        if (!AcpSessionOwnership.Dispatch(session, resolveOwner, _ => DispatchProjected(session, @event)))
        {
            return null;
        }
'''
GATE_OFF = r'''        DispatchProjected(session, @event);
'''

# ---- D: 后代排空传空 parents ----
DRAIN = r'''    private static async Task DrainOwnedAgents(
        IReadOnlyList<string> owned,
        Func<SessionId, IAgent?> agentOf,
        Func<IReadOnlyList<IAgent>, Task> drainDescendants)
    {
        var parents = new List<IAgent>(owned.Count);
'''
DRAIN_OFF = r'''    private static async Task DrainOwnedAgents(
        IReadOnlyList<string> owned,
        Func<SessionId, IAgent?> agentOf,
        Func<IReadOnlyList<IAgent>, Task> drainDescendants)
    {
        owned = [];
        var parents = new List<IAgent>(owned.Count);
'''

MUTATIONS = [
    ("M1046-A", STORE, META_CHECK, META_CHECK_OFF,
     "RealImageStoreRejectsMissingCorruptAndMalformedRef"),
    ("M1046-B", TAIL, IMAGE_BRANCH, IMAGE_BRANCH_SKIP,
     "OutputTailProjectsTextAndRealImageInBlockOrder"),
    ("M1046-C", RUNTIME, GATE, GATE_OFF,
     "RuntimeRejectsForeignSessionAndWiresDrainToRegistry"),
    ("M1046-D", RUNTIME, DRAIN, DRAIN_OFF,
     "RuntimeRejectsForeignSessionAndWiresDrainToRegistry"),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.AcpProductionBridgeTests\.(\w+)")


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            ["dotnet", "test", str(PROJECT), "--no-build",
             "--filter", "FullyQualifiedName~AcpProductionBridgeTests",
             "--logger", "console;verbosity=minimal"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=90,
        )
        return proc.returncode, proc.stdout + proc.stderr
    except subprocess.TimeoutExpired as error:
        return -1, (error.stdout or "") + (error.stderr or "")


def red_methods(output: str) -> set[str]:
    found = set()
    for line in output.splitlines():
        if "失败 " in line or "[FAIL]" in line:
            match = FAIL_RE.search(line)
            if match:
                found.add(match.group(1))
    return found


def main() -> int:
    originals = {p: read(p) for p in {m[1] for m in MUTATIONS}}
    anchors = {label: originals[path][0].count(old) for label, path, old, _, _ in MUTATIONS}
    if any(v != 1 for v in anchors.values()):
        print(f"ANCHOR {anchors}")
        return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1046")}
    rows = []
    try:
        for label, path, old, new, expected_method in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            mutated = base.replace(old, new, 1)
            if mutated == base:
                rows.append((label, expected_method, set(), "NOOP"))
                continue
            write(path, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected_method, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-900:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1046_{label}.log").write_text(output, encoding="utf-8")
                actual = red_methods(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = set() if expected_method in actual else {expected_method}
                rows.append((label, expected_method, actual, verdict, missed))
                print(f"{label} {verdict} actual={sorted(actual)} expected={expected_method}")
            finally:
                write(path, base, newline)
    finally:
        for path, (text, newline) in originals.items():
            write(path, text, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output and "失败:     0" in output and "总计:     7" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for row in rows:
        label, expected, actual, verdict, *rest = row
        missed = rest[0] if rest else {expected}
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
