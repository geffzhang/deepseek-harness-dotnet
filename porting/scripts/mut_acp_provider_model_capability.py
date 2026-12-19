r"""§1054 定向变异：acp-app 的 provider/model 配置驱动 initialize 图片能力位。

判据：Dsh.Acp.Tests 的 AcpProfileConfigTests（6 条）与 AcpProcessHostTests（4 条新增）。

  M1054-A provider 上游字面量写错 → UpstreamDefaults... 红。
  M1054-B model 上游字面量写错 → UpstreamDefaults... 红。
  M1054-C Create 忽略显式 provider → 配置显式路由与 wire 能力门两条红。
  M1054-D Create 忽略显式 model → 配置显式路由与 wire 能力门两条红。
  M1054-E ProcessHost 不调用能力门、写死 false → 两条正对照 wire 红。
  M1054-F ProcessHost 不把能力位传给 runtime → 两条正对照 wire 红。
  M1054-G Runtime 不把能力位传给桥 → 两条正对照 wire 红。
  M1054-H BridgeHost 不把能力位传给 handler → 两条正对照 wire 红。

用法：python porting/scripts/mut_acp_provider_model_capability.py [M1054-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
CONFIG = REPO / "src/Dsh.Acp/AcpProfileConfig.cs"
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
BRIDGE = REPO / "src/Dsh.Acp/AcpBridgeHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

UPSTREAM_DEFAULTS = "AcpProfileConfigTests.UpstreamDefaultsMatchTheAcpAppPatchRows"
EXPLICIT_CONFIG = "AcpProfileConfigTests.CreateKeepsTheExplicitProviderAndModelRoute"
WIRE_POSITIVE = "AcpProcessHostTests.ConfiguredRouteAndFactsAdvertiseImageInputOnInitialize"
WIRE_EXPLICIT = "AcpProcessHostTests.ExplicitProviderAndModelAreUsedByTheCapabilityGate"

PROVIDER_LITERAL = r'    public const string UpstreamProvider = "deepseek-official";'
PROVIDER_LITERAL_OFF = r'    public const string UpstreamProvider = "deepseek-wrong";'

MODEL_LITERAL = r'    public const string UpstreamModel = "deepseek-v4-flash";'
MODEL_LITERAL_OFF = r'    public const string UpstreamModel = "deepseek-wrong-model";'

CREATE_PROVIDER = r"            provider ?? UpstreamProvider,"
CREATE_PROVIDER_OFF = r"            UpstreamProvider,"

CREATE_MODEL = r"            model ?? UpstreamModel);"
CREATE_MODEL_OFF = r"            UpstreamModel);"

GATE_CALL = (
    "        var imagePromptEnabled = AcpContent.SupportsAcpImagePrompts("
    "\n            options.ImagePromptFacts, profile.Provider, profile.Model);"
)
GATE_CALL_OFF = "        var imagePromptEnabled = false;"

HOST_PASS = (
    "            options.PromptExecutor,"
    "\n            imagePromptEnabled,"
    "\n            profile.SessionListPageSize,"
)
HOST_PASS_OFF = (
    "            options.PromptExecutor,"
    "\n            false,"
    "\n            profile.SessionListPageSize,"
)

# §1056 在 imagePromptEnabled 与 promptExecutor 之间插了 configOptionsFactory；
# §1066 又在尾部加了 deliveryDrainer/descendantDrainer；锚点收窄到含新参数的连续块，
# 变异语义不变（能力位写死 false）。
RUNTIME_PASS = (
    "        _host = new AcpBridgeHost("
    "\n            input, output,"
    "\n            imagePromptEnabled: imagePromptEnabled,"
    "\n            configOptionsFactory: configOptionsFactory,"
    "\n            promptExecutor: promptExecutor,"
)
RUNTIME_PASS_OFF = (
    "        _host = new AcpBridgeHost("
    "\n            input, output,"
    "\n            imagePromptEnabled: false,"
    "\n            configOptionsFactory: configOptionsFactory,"
    "\n            promptExecutor: promptExecutor,"
)

# §1058 给 production Register 路径插了 cancelAutonomousWork 参数；能力门 wire 判据走这条
# （legacy 那条只有 4 参数、不被判据覆盖），锚点改打 production 块，否则改 legacy 的 imagePromptEnabled 假绿。
BRIDGE_PASS = (
    "                Sessions,"
    "\n                cancelAutonomousWork,"
    "\n                imagePromptEnabled,"
    "\n                configOptionsFactory,"
)
BRIDGE_PASS_OFF = (
    "                Sessions,"
    "\n                cancelAutonomousWork,"
    "\n                false,"
    "\n                configOptionsFactory,"
)


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


MUTATIONS = [
    ("M1054-A", CONFIG, PROVIDER_LITERAL, PROVIDER_LITERAL_OFF,
     {UPSTREAM_DEFAULTS, EXPLICIT_CONFIG}),  # 同一因：显式路由测试也断言 Create() 的默认值
    ("M1054-B", CONFIG, MODEL_LITERAL, MODEL_LITERAL_OFF,
     {UPSTREAM_DEFAULTS, EXPLICIT_CONFIG}),  # 同一因：显式路由测试也断言 Create() 的默认值
    ("M1054-C", CONFIG, CREATE_PROVIDER, CREATE_PROVIDER_OFF,
     {EXPLICIT_CONFIG, WIRE_EXPLICIT}),
    ("M1054-D", CONFIG, CREATE_MODEL, CREATE_MODEL_OFF,
     {EXPLICIT_CONFIG, WIRE_EXPLICIT}),
    ("M1054-E", HOST, GATE_CALL, GATE_CALL_OFF, {WIRE_POSITIVE, WIRE_EXPLICIT}),
    ("M1054-F", HOST, HOST_PASS, HOST_PASS_OFF, {WIRE_POSITIVE, WIRE_EXPLICIT}),
    ("M1054-G", RUNTIME, RUNTIME_PASS, RUNTIME_PASS_OFF, {WIRE_POSITIVE, WIRE_EXPLICIT}),
    ("M1054-H", BRIDGE, BRIDGE_PASS, BRIDGE_PASS_OFF, {WIRE_POSITIVE, WIRE_EXPLICIT}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1054")}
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
                (LOGDIR / f"mut1054_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"总计:\s*609", output) is not None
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
