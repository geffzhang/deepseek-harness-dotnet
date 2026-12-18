r"""§1053 定向变异：acp-app 配置层两个真消费者各有牙齿。

判据：Dsh.Acp.Tests 的 AcpProfileConfigTests（4 条）与新增 AcpProcessHostTests（2 条）。

  M1053-A persona 模板占位符写错 → UpstreamDefaults... 红。
  M1053-B 默认每页条数不是上游的 100 → UpstreamDefaults... 红。
  M1053-C Create 不解析部署方给的 page size → 配置解析与 wire 分页两条红。
  M1053-D persona 渲染不做替换 → 纯渲染与 wire persona 两条红。
  M1053-E handler 不用传入的 page size → wire 分页红。
  M1053-F ProcessHost 不把 profile 的 page size 传给 runtime → wire 分页红。
  M1053-G ProcessHost 不把 persona renderer 传给 runtime → wire persona 红。

用法：python porting/scripts/mut_acp_profile_config.py [M1053-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
CONFIG = REPO / "src/Dsh.Acp/AcpProfileConfig.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

PERSONA_LITERAL = (
    '    public const string UpstreamPersonaPrefix ='
    '\n        "You are a coding agent powered by the {{model}} model.";'
)
PERSONA_LITERAL_OFF = (
    '    public const string UpstreamPersonaPrefix ='
    '\n        "You are a coding agent powered by the {model} model.";'
)

# §1056 给 UpstreamAcpApp 默认值多传了 UpstreamProvider/UpstreamModel 两格；
# 锚点跟着收窄到当前唯一行，变异语义不变（每页条数从上游 100 改成 1）。
DEFAULT_ROW = r"        new(AcpSessionList.DefaultPageSize, UpstreamPersonaPrefix, UpstreamProvider, UpstreamModel);"
DEFAULT_ROW_OFF = r"        new(1, UpstreamPersonaPrefix, UpstreamProvider, UpstreamModel);"

RESOLVE_PAGE = r"            AcpSessionList.ResolvePageSize(sessionListPageSize),"
RESOLVE_PAGE_OFF = r"            100,"

RENDER = r'        return PersonaPrefix.Replace("{{model}}", selection.Model, StringComparison.Ordinal);'
RENDER_OFF = r"        return PersonaPrefix;"

HANDLER_PAGE = r"                    cwd, decodedCursor, realPath, pageSize: sessionListPageSize,"
HANDLER_PAGE_OFF = r"                    cwd, decodedCursor, realPath, pageSize: AcpSessionList.DefaultPageSize,"

HOST_PAGE = r"            profile.SessionListPageSize,"
HOST_PAGE_OFF = r"            AcpSessionList.DefaultPageSize,"

HOST_RENDER = r"            profile.RenderPersona,"
HOST_RENDER_OFF = r"            null,"


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:60]!r}")
    return text.replace(old, new, 1)


MUTATIONS = [
    ("M1053-A", CONFIG, PERSONA_LITERAL, PERSONA_LITERAL_OFF,
     {"AcpProfileConfigTests.UpstreamDefaultsMatchTheAcpAppPatchRows"}),
    ("M1053-B", CONFIG, DEFAULT_ROW, DEFAULT_ROW_OFF,
     {"AcpProfileConfigTests.UpstreamDefaultsMatchTheAcpAppPatchRows"}),
    ("M1053-C", CONFIG, RESOLVE_PAGE, RESOLVE_PAGE_OFF,
     {"AcpProfileConfigTests.CreateResolvesPageSizeAndKeepsTheExplicitTemplate",
      "AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire"}),
    ("M1053-D", CONFIG, RENDER, RENDER_OFF,
     {"AcpProfileConfigTests.PersonaRendererSubstitutesOnlyTheModelPlaceholder",
      "AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor"}),
    ("M1053-E", HANDLERS, HANDLER_PAGE, HANDLER_PAGE_OFF,
     {"AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire",
      "AcpSessionListPersistenceTests.ListReadsInjectedPersistedHeadersAfterValidatingRequest"}),
    ("M1053-F", HOST, HOST_PAGE, HOST_PAGE_OFF,
     {"AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire"}),
    ("M1053-G", HOST, HOST_RENDER, HOST_RENDER_OFF,
     {"AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build", "--nologo",
         "--logger", "console;verbosity=minimal"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace", timeout=180,
    )
    return proc.returncode, proc.stdout + proc.stderr


FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.(\w+)\.(\w+)(?:\(([^)]*)\))?")


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method, _ = match.groups()
            found.add(f"{cls}.{method}")
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def main() -> int:
    originals = {path: read(path) for path in {m[1] for m in MUTATIONS}}
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1053")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            write(path, replace_once(base, old, new), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), expected, set()))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1053_{label}.log").write_text(output, encoding="utf-8")
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, expected, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(path, base, newline)
    finally:
        for path, (base, newline) in originals.items():
            write(path, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output
        and "失败:     0" in output
        and re.search(r"总计:\s*512", output) is not None
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, expected, missed in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
