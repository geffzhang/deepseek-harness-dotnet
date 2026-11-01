"""§199 的变异测试（`sandbox/sandbox-policy` 的部署策略与会话覆盖）。

模板照 §197 那份（`mutate_timeouts.py`），五条硬要求原样保留：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、
脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**（§185：被 SIGTERM 打断时 `finally`
不跑，先拍快照会把脏源码写进 pristine）。

这一片的三个特点：

1. **五个源文件同一个目录**（`src/Dsh.Sandbox.Policy`），快照只需要一个桶。
2. **没有一条靠真实时间或网络**：服务是同步的，判据 0.5 秒跑完 ⇒ 没有 TIMEOUT 这一族。
   唯一碰宿主的判据是"跨 TMPDIR 字节稳定"，它改的是环境变量、不是等时间。
3. **配置 schema 与构造函数各拒一次**（内核 `Fiber.ResolveConfig` 走 schema，构造函数走
   `ResolveWorkspaceRoot`），所以"拒绝"类变异要看清命中哪一条。

  M1  Apply 只在状态为空时折叠（第二条切换被忽略）
  M2  Apply 忽略 sandbox/mode 事件
  M3  Init 返回 read-only 而不是 null（"没有被切换过"消失）
  M4  Resolve 丢掉批准覆盖
  M5  Resolve 丢掉会话覆盖
  M6  Resolve 让配置的根压过会话 cwd
  M7  ResolveWorkspaceRoot 不校验绝对性
  M8  ResolveWorkspaceRoot 做归一化（Path.GetFullPath）
  M9  ResolveWorkspaceRoot 用 Path.IsPathFullyQualified 判绝对
  M10 read-only 正文少句末句号
  M11 workspace-write 正文不引用根（不加引号）
  M12 Quote 不转义反斜杠
  M13 Quote 不转义孤立代理项
  M14 配置缺省模式改成 workspace-write
  M15 没有装配主体时仍渲染部署默认策略
  M16 运行时上下文注册到全局层（caller 传 null）

⚠️ **故意不写的两条**：
① `StateVersion` 从 1 改成 2——本仓没有任何判据读它（注册表只在"同键异版本重复注册"时才看，
   而那是 `Dsh.Session.Projection.Tests` 的事），改它一条都不会红。
② `Register(..., ctx)` 的 caller 传 null——上游也没有判据钉"卸载插件后键一起消失"，
   本仓的 HMR 判据判的是**服务**与**上下文**两件，不判键；造一条假变异只会记成 GREEN。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCE = REPO / "src" / "Dsh.Sandbox.Policy"
SOURCES = [SOURCE]

SUITES = {
    "policy": (
        REPO / "test" / "Dsh.Sandbox.Policy.Tests" / "Dsh.Sandbox.Policy.Tests.csproj",
        REPO / "test" / "Dsh.Sandbox.Policy.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Sandbox.Policy.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-sandbox-policy-pristine"
LOCK = PRISTINE.parent / "mut-sandbox-policy.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名，报告里好读） ────────────────────────────────────
DEFAULTS_READ_ONLY = "DefaultsToReadOnlyUnderTheProcessDirectory"
PRESERVES_ROOT = "PreservesAnAbsoluteExecutionWorldRootWithoutHostNormalization"
REJECTS_RELATIVE = "RejectsARelativeDeploymentWorkspaceRootAtLoad"
AGENTLESS = "ResolvesTheDeploymentPolicyForAnAgentlessCall"
PER_SESSION = "ResolvesEachSessionModeAndCwdTogetherWithoutChangingTheFallback"
LEXICAL_CWD = "PreservesALexicallyUnresolvableSessionCwdForItsEnforcingProvider"
APPROVED_WINS = "LetsAnApprovedModeOutrankTheSessionModeWhileRetainingItsRoot"
NO_CWD_FALLBACK = "UsesTheConfiguredRootWhenASessionHasNoCwd"
REJECTS_MODE = "RejectsAModeOutsideTheClosedVocabularyAtLoad"
HMR = "DisposesTheServiceAndContextContributionFromAChildFiber"
EXACT_RENDER = "RendersTheExactPolicyWithoutACapabilityInventory"
TMP_STABLE = "KeepsTheRenderedPromptByteStableAcrossHostTempDirectoryChanges"
LATEST_SWITCH = "ReflectsTheLatestDurableSwitchOnTheNextAssemblyAndStaysByteStableOtherwise"
RESUME = "ReconstructsResumedPolicyFromTheSessionLogAndOmitsDiagnosticsWithoutAnAgent"
ESCAPES = "EscapesArgumentsLikeJsonStringify"
MODES_LIST = "ListsEveryModeForAdvertisementAndValidation"
FOLDS_LAST = "FoldsToTheLastSwitchOrNullWithoutOne"
ONE_EVENT = "AppendsExactlyOneEventPerSwitch"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 Apply 只在状态为空时折叠",
        [("SandboxModeProjection.cs",
          "        sessionEvent is SandboxModeEvent modeEvent",
          "        state is null && sessionEvent is SandboxModeEvent modeEvent")],
        [FOLDS_LAST, LATEST_SWITCH],
        "policy",
    ),
    (
        "M2 Apply 忽略 sandbox/mode",
        [("SandboxModeProjection.cs",
          "            ? JsonValue.Create(SandboxModes.ToWire(modeEvent.Mode))",
          "            ? state")],
        [FOLDS_LAST, LATEST_SWITCH, PER_SESSION],
        "policy",
    ),
    (
        "M3 Init 返回 read-only",
        [("SandboxModeProjection.cs",
          "    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => null;",
          "    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>\n"
          '        JsonValue.Create("read-only");')],
        [FOLDS_LAST, DEFAULTS_READ_ONLY],
        "policy",
    ),
    (
        "M4 Resolve 丢掉批准覆盖",
        [("SandboxPolicyService.cs",
          "        var mode = request.Mode\n"
          "            ?? (session is null ? null : OverrideOf(session))",
          "        var mode = (session is null ? null : OverrideOf(session))")],
        [APPROVED_WINS],
        "policy",
    ),
    (
        "M5 Resolve 丢掉会话覆盖",
        [("SandboxPolicyService.cs",
          "            ?? (session is null ? null : OverrideOf(session))\n"
          "            ?? DefaultMode;",
          "            ?? DefaultMode;")],
        [PER_SESSION, LATEST_SWITCH, RESUME],
        "policy",
    ),
    (
        "M6 Resolve 让配置的根压过会话 cwd",
        [("SandboxPolicyService.cs",
          "        var root = ResolveWorkspaceRoot(session?.Header.Cwd ?? WorkspaceRoot);",
          "        var root = ResolveWorkspaceRoot(WorkspaceRoot);")],
        [PER_SESSION, LEXICAL_CWD, LATEST_SWITCH, APPROVED_WINS],
        "policy",
    ),
    (
        "M7 ResolveWorkspaceRoot 不校验绝对性",
        [("SandboxPolicyService.cs",
          "        if (!SessionFormatPaths.IsAbsolute(path))\n"
          "        {\n"
          "            throw new InvalidOperationException(\n"
          '                "sandbox-policy: workspace root must be an absolute execution-world path");\n'
          "        }\n\n",
          "")],
        [REJECTS_RELATIVE],
        "policy",
    ),
    (
        "M8 ResolveWorkspaceRoot 做归一化",
        [("SandboxPolicyService.cs",
          "        return path;\n    }\n}",
          "        return Path.GetFullPath(path);\n    }\n}")],
        [PRESERVES_ROOT, LEXICAL_CWD],
        "policy",
    ),
    (
        "M9 用 Path.IsPathFullyQualified 判绝对",
        [("SandboxPolicyService.cs",
          "        if (!SessionFormatPaths.IsAbsolute(path))",
          "        if (!Path.IsPathFullyQualified(path))")],
        [PRESERVES_ROOT, LEXICAL_CWD],
        "policy",
    ),
    (
        "M10 read-only 正文少句末句号",
        [("SandboxPolicyPrompt.cs",
          '                + "it returns.",',
          '                + "it returns",')],
        [EXACT_RENDER],
        "policy",
    ),
    (
        "M11 workspace-write 正文不引用根",
        [("SandboxPolicyPrompt.cs",
          "{Quote(policy.WorkspaceRoot)}",
          "{policy.WorkspaceRoot}")],
        [EXACT_RENDER, LATEST_SWITCH, ESCAPES],
        "policy",
    ),
    (
        "M12 Quote 不转义反斜杠",
        [("SandboxPolicyPrompt.cs",
          '                    builder.Append("\\\\\\\\");',
          "                    builder.Append('\\\\');")],
        [ESCAPES],
        "policy",
    ),
    (
        "M13 Quote 不转义孤立代理项",
        [("SandboxPolicyPrompt.cs",
          "                else\n"
          "                {\n"
          "                    AppendCodeUnitEscape(builder, unit);\n"
          "                }",
          "                else\n"
          "                {\n"
          "                    builder.Append(unit);\n"
          "                }")],
        [ESCAPES],
        "policy",
    ),
    (
        "M14 配置缺省模式改成 workspace-write",
        [("SandboxPolicyConfig.cs",
          "            .Default(SandboxModes.ToWire(SandboxPolicyConfig.DefaultMode)),",
          "            .Default(SandboxModes.ToWire(SandboxMode.WorkspaceWrite)),")],
        [DEFAULTS_READ_ONLY],
        "policy",
    ),
    (
        "M15 无主体时仍渲染部署默认策略",
        [("SandboxPolicyService.cs",
          "                        ? SandboxPolicyPrompt.Render(Resolve(new SandboxPolicyRequest(subject.Session)))\n"
          "                        : string.Empty),",
          "                        ? SandboxPolicyPrompt.Render(Resolve(new SandboxPolicyRequest(subject.Session)))\n"
          "                        : SandboxPolicyPrompt.Render(Resolve())),")],
        [RESUME],
        "policy",
    ),
    (
        "M16 上下文注册到全局层",
        [("SandboxPolicyService.cs",
          "            },\n            caller);",
          "            },\n            null);")],
        [HMR],
        "policy",
    ),
]


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-sandbox-policy-run.txt"
    with log.open("wb") as handle:
        try:
            code = subprocess.run(
                command,
                stdout=handle,
                stderr=subprocess.STDOUT,
                timeout=timeout,
                cwd=cwd,
                check=False,
            ).returncode
        except subprocess.TimeoutExpired:
            return 124, log.read_text(encoding="utf-8", errors="replace")
    return code, log.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    return SOURCE


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for index, source in enumerate(SOURCES):
        bucket = PRISTINE / f"{index:02d}-{source.name}"
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for index, source in enumerate(SOURCES):
        for path in (PRISTINE / f"{index:02d}-{source.name}").iterdir():
            target = source / path.name
            shutil.copyfile(path, target)
            os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            return match
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return re.match(r"(?P<all>.*)", f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}")
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected, suite in MUTATIONS:
        if suite.partition("#")[0] not in SUITES:
            print(f"{label}: UNKNOWN SUITE {suite}", flush=True)
            problems += 1
        for filename, old, _new in patches:
            target = target_of(filename) / filename
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def baseline(suites):
    """选中的判据工程都要绿：任何一格红着，后面每一格的红都不可信。

    ⚠️ 判据 exe 一律从**仓库根目录**跑（`cwd=REPO`），并且跑两遍。
    """
    verdicts = {}
    for suite in sorted(suites):
        project, runner = SUITES[suite.partition("#")[0]]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            print(f"BASELINE BUILD FAILED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None

        found = None
        for attempt in (1, 2):
            code, out = run([str(runner)], timeout=180, cwd=REPO)
            found = summary(out)
            print(f"BASELINE {suite} (attempt {attempt}): "
                  f"{found.group(0) if found else '<no summary line>'}", flush=True)
            if code == 0 and found is not None:
                break
            found = None

        if found is None:
            print(f"BASELINE IS RED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None
        verdicts[suite] = found
    return verdicts


def run_all():
    for image in ("Dsh.Sandbox.Policy.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    chosen = [entry for entry in MUTATIONS if not ONLY or entry[0].split()[0] in ONLY]
    suites = {entry[3] for entry in chosen}

    if baseline(suites) is None:
        return 4

    snapshot()
    total = sum(1 for bucket in PRISTINE.iterdir() for _ in bucket.iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    verdicts = []
    for label, patches, expected, suite in chosen:
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename) / filename
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        base, _, klass = suite.partition("#")
        project, runner = SUITES[base]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        command = [str(runner)]
        if klass:
            command += ["-class", f"Dsh.Sandbox.Policy.Tests.{klass}"]
        code, out = run(command, timeout=180, cwd=REPO)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    after = baseline(suites)
    print(f"RESTORE: {'ok' if after else 'FAILED'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


def main():
    if CHECK_ONLY:
        return check_fragments()

    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


if __name__ == "__main__":
    sys.exit(main())
