r"""§1044 定向变异：外部子代理发布鉴权三态判据各有牙齿。

判据：SubagentExternalActivationTests.StartRechecksPublicationAuthorityAfterStartListenerChange
的三态（change = drain / parent-detach / parent-replace）。

M2200 删掉 emit 后的 CheckPublicationAdmission 重检 → drain 态不再被拒（应红）。
M2201 删掉 emit 后的 UNAUTHORIZED 父代理身份重检 → parent-detach / parent-replace 态不再被拒（应红）。
M2202 把 catalog 写入移回重检之前 → 三态的「catalog 无痕」断言红（同一因 collateral）。

用法：python porting/scripts/mut_publication_authority.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
RUNTIME = REPO / "src/Dsh.AgentLoop/SubagentRuntime.cs"
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
METHOD = "Dsh.AgentLoop.Tests.SubagentExternalActivationTests.StartRechecksPublicationAuthorityAfterStartListenerChange"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Windows/Temp"))

CHECK = "            lifecycle.CheckPublicationAdmission(request.Parent);\n"
UNAUTH = """            if (!ReferenceEquals(registry.Get(request.Parent.Id), request.Parent))
            {
                throw new SubagentError("subagent parent is no longer live", "UNAUTHORIZED");
            }
"""
CATALOG = """            // ⚠️ catalog 也写在重检之后（上游 `establishExternalCatalogChild` 在 assertAdmitting／
            //    assertLiveParent 之后、announce 之前）。写在重检之前会让一次被拒的发布在父会话里
            //    留下孤立记录——判据用"catalog 无痕"钉住这个顺序。
            if (delivery == SubagentDelivery.Parent)
            {
                SubagentCatalog.EstablishExternal(
                    request.Parent.Session,
                    run.Id,
                    request.Label,
                    TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds());
            }
"""
EMIT = """            EmitExternalLifecycleEvent(
                request.Parent,
                SubagentLifecycleEventNames.Start,
                new SubagentRunInfo(runId, provider.Name, run.Id, Local: false));
"""


def drop_check(text: str) -> str:
    return text.replace(CHECK, "", 1)


def drop_unauth(text: str) -> str:
    return text.replace(UNAUTH, "", 1)


def move_catalog_before_check(text: str) -> str:
    # 把 catalog 块从重检之后挪到 emit 之前（恢复本刀改前的错误顺序）。
    without = text.replace(CATALOG, "", 1)
    return without.replace(EMIT, CATALOG + "\n" + EMIT, 1)


def build() -> tuple[int, str]:
    # 增量构建：v3 自托管 runner 的源码变异只会重编 Dsh.AgentLoop 与测试两个工程。
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    # xUnit v3 自托管 runner 用 -method 过滤，只跑本判据的三态（整份有已知挂死家族）。
    try:
        proc = subprocess.run(
            [str(EXE), "-method", METHOD],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=60,
        )
        return proc.returncode, proc.stdout + proc.stderr
    except subprocess.TimeoutExpired as error:
        return -1, (error.stdout or "") + (error.stderr or "")


# xUnit v3 失败行： 失败 Dsh.AgentLoop.Tests.SubagentExternalActivationTests.<Method>(change: "drain")
CASE_RE = re.compile(r'StartRechecksPublicationAuthorityAfterStartListenerChange\(change: "(drain|parent-detach|parent-replace)"\)')


def red_cases(output: str) -> set[str]:
    found = set()
    for line in output.splitlines():
        if ("失败 " in line or "[FAIL]" in line or "Failed " in line) and CASE_RE.search(line):
            found.add(CASE_RE.search(line).group(1))
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    # 归一成 LF 供锚点匹配；写回时再按原行尾还原。
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    # 先写临时文件再原子替换，避免中途异常把源码截断成 0 字节（§1043 事故）。
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


MUTATIONS = [
    ("M2200", drop_check, {"drain"}),
    ("M2201", drop_unauth, {"parent-detach", "parent-replace"}),
    ("M2202", move_catalog_before_check, {"drain", "parent-detach", "parent-replace"}),
]


def main() -> int:
    original = read(RUNTIME)
    src, _ = original
    anchors = {
        "check": src.count(CHECK),
        "unauth": src.count(UNAUTH),
        "catalog": src.count(CATALOG),
        "emit": src.count(EMIT),
    }
    if any(v != 1 for v in anchors.values()):
        print(f"ANCHOR {anchors}")
        return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, transform, expected in MUTATIONS:
            if only and label not in only:
                continue
            mutated = transform(src)
            if mutated == src:
                rows.append((label, expected, set(), "NOOP"))
                print(f"{label} NOOP")
                continue
            write(RUNTIME, mutated, original[1])
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1044_{label}.log").write_text(output, encoding="utf-8")
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(RUNTIME, original[0], original[1])
    finally:
        write(RUNTIME, original[0], original[1])

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and ("Total: 3, Errors: 0, Failed: 0" in output
             or ("已通过!" in output and "失败:     0" in output))
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected <= actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected - actual)} "
            f"extra={sorted(actual - expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
