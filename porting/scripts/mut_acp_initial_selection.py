r"""§1055 定向变异：acp-app provider/model 进会话初始路由真接线。

判据：Dsh.Acp.Tests 的 AcpProfileConfigTests（+1）与 AcpProcessHostTests（+4）。

  M1055-A InitialSelection 丢掉 model 缺席守卫 → 配置判据红。
  M1055-B InitialSelection 丢掉 provider 缺席守卫 → 配置判据红。
  M1055-C InitialSelection 写错 model → 配置 + session/new currentValue + prompt persona 三红。
  M1055-D ProcessHost 不造默认控制器 → session/new currentValue 与 persona 两红。
  M1055-E 默认控制器不使用 profile 初始路由 → 同上两红。
  M1055-F session/new 的 configOptionsFactory 回空数组 → session/new 与宿主工厂优先两红。
  M1055-G ProcessHost 仍把宿主工厂原样传下去（只丢 prompt 侧默认工厂）→ persona 红。
  M1055-H Runtime 不把 configOptionsFactory 传给桥 → session/new 与宿主工厂优先两红。
  M1055-I 默认工厂忽略宿主工厂优先级 → 宿主工厂优先判据红。

用法：python porting/scripts/mut_acp_initial_selection.py [M1055-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
CONFIG = REPO / "src/Dsh.Acp/AcpProfileConfig.cs"
# §1056 把 initialSelection 的 null 守卫从 AcpProfileConfig 上移到 AcpDeploymentRouting，
# A/B/C 三条守卫变异的落点跟着迁过去（参数名 Provider/Model → provider/model）。
ROUTING = REPO / "src/Dsh.Acp/AcpDeploymentRouting.cs"
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

CONFIG_TEST = "AcpProfileConfigTests.InitialSelectionMirrorsTheUpstreamFallbackRule"
WIRE_NEW = "AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions"
WIRE_PERSONA = "AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory"
WIRE_HOST = "AcpProcessHostTests.HostFactoryStillWinsOverProfileFallback"

GUARD_AND_SELECTION = (
    "        provider is null || model is null"
    "\n            ? null"
    "\n            : new ModelSelection { Provider = provider, Model = model };"
)
# 只改守卫会让可空值赋给 required string 触发 CS8601（INVALID_BUILD 不算红），
# 所以同时用 ?? string.Empty 把少判的那一格补成合法值。
GUARD_A_OFF = (
    "        provider is null"
    "\n            ? null"
    '\n            : new ModelSelection { Provider = provider, Model = model ?? string.Empty };'
)
GUARD_B_OFF = (
    "        model is null"
    "\n            ? null"
    '\n            : new ModelSelection { Provider = provider ?? string.Empty, Model = model };'
)

SELECTION = "            : new ModelSelection { Provider = provider, Model = model };"
SELECTION_OFF = '            : new ModelSelection { Provider = provider, Model = "wrong-model" };'

DEFAULT_GUARD = "        if (modelControlFactory is null && options.ModelCatalog is not null)"
DEFAULT_GUARD_OFF = "        if (options.ModelCatalog is null && options.ModelCatalog is not null)"
PRIORITY_GUARD_OFF = "        if (options.ModelCatalog is not null)"

# §1056 profile.InitialSelection 收拢为 AcpDeploymentRouting.InitialSelection(Provider, Model)，且调用折成两行。
INITIAL = (
    "            var initial = AcpDeploymentRouting.InitialSelection(\n"
    "                profileAgentOptions.Provider, profileAgentOptions.Model);"
)
INITIAL_OFF = "            ModelSelection? initial = null;"

OPTIONS_FACTORY = (
    "            configOptionsFactory = sessionId =>"
    "\n                modelControlFactory(sessionId).OptionsAsync().AsTask();"
)
OPTIONS_FACTORY_OFF = (
    "            configOptionsFactory = _ =>"
    "\n                Task.FromResult<IReadOnlyList<AcpConfigOption>>([]);"
)

# §1056/§1066 在该调用尾部续了 deliveryServices/settleDrainer 等参数，结尾 ); 变 ,。
HOST_FACTORY_PASS = (
    "            profile.RenderPersona,"
    "\n            modelControlFactory,"
    "\n            configOptionsFactory,"
)
HOST_FACTORY_PASS_OFF = (
    "            profile.RenderPersona,"
    "\n            options.ModelControlFactory,"
    "\n            configOptionsFactory,"
)

RUNTIME_OPTIONS_PASS = "            configOptionsFactory: configOptionsFactory,"
RUNTIME_OPTIONS_PASS_OFF = "            configOptionsFactory: null,"


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


MUTATIONS = [
    ("M1055-A", ROUTING, GUARD_AND_SELECTION, GUARD_A_OFF, {CONFIG_TEST}),
    ("M1055-B", ROUTING, GUARD_AND_SELECTION, GUARD_B_OFF, {CONFIG_TEST}),
    ("M1055-C", ROUTING, SELECTION, SELECTION_OFF,
     {CONFIG_TEST, WIRE_NEW, WIRE_PERSONA}),
    ("M1055-D", HOST, DEFAULT_GUARD, DEFAULT_GUARD_OFF, {WIRE_NEW, WIRE_PERSONA}),
    ("M1055-E", HOST, INITIAL, INITIAL_OFF, {WIRE_NEW, WIRE_PERSONA}),
    ("M1055-F", HOST, OPTIONS_FACTORY, OPTIONS_FACTORY_OFF, {WIRE_NEW, WIRE_HOST}),
    # configOptionsFactory 闭包仍抓着本地默认工厂，所以 session/new 不红；
    # runtime 收到的 modelControlFactory 变回宿主原值，只有 persona 这条 prompt 判据咬住。
    ("M1055-G", HOST, HOST_FACTORY_PASS, HOST_FACTORY_PASS_OFF, {WIRE_PERSONA}),
    ("M1055-H", RUNTIME, RUNTIME_OPTIONS_PASS, RUNTIME_OPTIONS_PASS_OFF, {WIRE_NEW, WIRE_HOST}),
    ("M1055-I", HOST, DEFAULT_GUARD, PRIORITY_GUARD_OFF, {WIRE_HOST}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1055")}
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
                (LOGDIR / f"mut1055_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"总计:\s*500", output) is not None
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
