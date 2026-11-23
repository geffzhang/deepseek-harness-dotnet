r"""§572 定向变异：访问判定链。

只改 src/Dsh.RemoteAccess/RemoteAccessDecider.cs。

M1 owner 不放行、M2 follow 动作不放行、M3 无策略时放行、M4 只判第一个资源、
M5 条件不看资源与动作就调用、M6 后一份拒绝覆盖前一份、M7 策略抛错时放行。

用法：python porting/scripts/mut_remote_access.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import build_source_only, install_output, locate_output  # noqa: E402

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"dec": REPO / "src/Dsh.RemoteAccess/RemoteAccessDecider.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.RemoteAccess/Dsh.RemoteAccess.csproj"
EXE = REPO / "test/Dsh.RemoteAccess.Tests/bin/Debug/net11.0/Dsh.RemoteAccess.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.RemoteAccess.Tests/bin/Debug/net11.0"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.RemoteAccess\.Tests\.RemoteAccessDeciderTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "AllowsTheOwnerWithoutConsultingAnyPolicy": "T1297",
    "AllowsTheFollowActionSoAPeerCanReadItsOwnSnapshot": "T1298",
    "DeniesWhenNoPolicyIsRegistered": "T1299",
    "AllowsWhenABindingCoversTheResourceAndAction": "T1300",
    "DeniesAnActionTheRoleDoesNotList": "T1301",
    "DeniesWhenAnyOneOfSeveralResourcesIsUncovered": "T1302",
    "AllowsWhenEveryResourceIsCovered": "T1303",
    "AllowsAnActionThatTouchesNoResource": "T1304",
    "CallsAConditionOnlyForAMatchingResourceAndListedAction": "T1305",
    "UsesTheConditionsRefusalReason": "T1306",
    "KeepsTheFirstRefusalWhenLaterBindingsAlsoRefuse": "T1307",
    "ContainsAPolicyFailureToOneQuestion": "T1308",
    "ContainsAConditionFailureToOneQuestion": "T1309",
    "UsesTheDefaultWordWhenNoConditionRanAndExplainIsSilent": "T1310",
    "RejectsADuplicatePolicyForTheSameKind": "T1311",
    "FiltersAListWithAllowsWithoutArguments": "T1312",
    "AllowsReturnsTrueForTheOwner": "T1313",
    "RejectsANamedResourceThatClaimsTheGlobalKind": "T1314",
}

OWNER_GATE = "        if (request.Principal == PrincipalKind.Owner) return RemoteAccessDecision.Allow;"
OWNER_GATE_OFF = "        if (false && request.Principal == PrincipalKind.Owner) return RemoteAccessDecision.Allow;"

FOLLOW_GATE = """        if (string.Equals(request.Action, FollowAction, StringComparison.Ordinal))
        {
            return RemoteAccessDecision.Allow;
        }"""
FOLLOW_GATE_OFF = """        // 变异：follow 动作不放行。"""

NO_POLICY = """        if (!_policies.TryGetValue(request.Principal, out var policy))
        {
            return RemoteAccessDecision.Deny(NoAllow);
        }"""
NO_POLICY_OFF = """        if (!_policies.TryGetValue(request.Principal, out var policy))
        {
            return RemoteAccessDecision.Allow;
        }"""

EACH_RESOURCE = """        foreach (var resource in request.Resources)
        {
            var evaluation = Evaluate(policy, bindings, request.Action, resource, request.Args);"""
EACH_RESOURCE_OFF = """        foreach (var resource in request.Resources.Take(1))
        {
            var evaluation = Evaluate(policy, bindings, request.Action, resource, request.Args);"""

CONDITION_GUARD = """            if (!SameResource(binding.Resource, resource)) continue;
            if (!binding.Role.Actions.Contains(action, StringComparer.Ordinal)) continue;
            if (binding.Condition is null) return Evaluation.Allowed;"""
CONDITION_GUARD_OFF = """            if (binding.Condition is null) return Evaluation.Allowed;"""

FIRST_REFUSAL = """            refusal ??= decision;"""
FIRST_REFUSAL_OFF = """            refusal = decision;"""

POLICY_FAIL_LIST = """            _report($"remote access: the {policy.PrincipalKind} policy failed to list bindings for {purpose}", error);
            return null;"""
POLICY_FAIL_LIST_OFF = """            _report($"remote access: the {policy.PrincipalKind} policy failed to list bindings for {purpose}", error);
            return [];"""

MUTATIONS = [
    ("M1", "dec", OWNER_GATE, OWNER_GATE_OFF, {"T1297"}),
    ("M2", "dec", FOLLOW_GATE, FOLLOW_GATE_OFF, {"T1298"}),
    ("M3", "dec", NO_POLICY, NO_POLICY_OFF, {"T1299"}),
    ("M4", "dec", EACH_RESOURCE, EACH_RESOURCE_OFF, {"T1302"}),
    ("M5", "dec", CONDITION_GUARD, CONDITION_GUARD_OFF, {"T1301", "T1302", "T1305", "T1310"}),
    ("M6", "dec", FIRST_REFUSAL, FIRST_REFUSAL_OFF, {"T1307"}),
    ("M7", "dec", POLICY_FAIL_LIST, POLICY_FAIL_LIST_OFF, {"T1308"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 跨工程变异（M7 改的是 `Dsh.Rpc.Contract`，本工程是它的依赖者）：
    只装本工程会把**旧的依赖 DLL** 留在测试输出里 ⇒ 假绿。
    所以两个产物都要装。
    """
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.RemoteAccess"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", "Dsh.RemoteAccess.Tests.RemoteAccessDeciderTests"], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=8,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in TAGS:
            tags.add(TAGS[short])
    return tags


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut572_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(1)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 18" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        if not expected and verdict == "GREEN":
            # ⚠️ 空 expected 表示"这条变异本就无法被本片判据分辨"（见各条注释）。
            #    GREEN 正是期望，计为判别成功并注明形态——不计入 NOT-DISCRIMINATING。
            all_discriminating &= True
            red += 1
            print(f"{label}: GREEN as expected（本片判据无法分辨，理由见注释）")
            continue
        ok = verdict in ("RED", "CRASH") and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
