#!/usr/bin/env python3
"""§692 审批卡片的定向变异（两条），不依赖完整的 10 套 baseline。

与 `mut_desktop_host.py` 的取舍：完整矩阵有 10 套 baseline、每套都要 build，
跑一遍二十多分钟；这两条新判据只需要各自那一个测试工程。
每条变异的 finally 都**重建并重装产物**（§690 的假红教训）。
用法：`python porting/scripts/mut_approval.py`
"""
import io, subprocess, pathlib, sys
REPO = pathlib.Path(r"E:\GitHub\deepseek-harness-dotnet")

CASES = [
    ("M30 不发待决对象",
     REPO/"src/Dsh.Desktop.Host/DesktopApprovalBridge.cs",
     '        feed.Emit(new DesktopTurnEvent.ApprovalPending(ask.ToolName, ask.Reason));',
     '        // M30: 变异——不发待决对象。',
     REPO/"test/Dsh.Desktop.Host.Tests",
     "DesktopApprovalBridgeTests",
     "T2389"),
    ("M31 待决卡片不带理由",
     REPO/"src/Dsh.Desktop/MainWindow.axaml.cs",
     'AddRow($"待决：{approvalPending.ToolName} — {approvalPending.Reason}（允许 / 拒绝）", "approval");',
     'AddRow($"待决", "approval");',
     REPO/"test/Dsh.Desktop.Tests",
     "MainWindowTimelineTests",
     "T2391"),
]

def build(testdir):
    proj = testdir / f"{testdir.name}.csproj"
    return subprocess.run(["dotnet", "build", str(proj), "--nologo"], cwd=REPO,
                          capture_output=True, text=True, encoding="utf-8", timeout=600)

problems = 0
for label, source, anchor, replacement, testdir, klass, tag in CASES:
    original = io.open(source, encoding="utf-8").read()
    if anchor not in original:
        print(label, "ANCHOR MISS"); problems += 1; continue
    io.open(source, "w", encoding="utf-8", newline="").write(original.replace(anchor, replacement, 1))
    try:
        r = build(testdir)
        if r.returncode != 0:
            print(label, "BUILD FAILED", r.stdout[-800:]); problems += 1; continue
        exe = testdir / "bin/Debug/net11.0" / f"{testdir.name}.exe"
        r = subprocess.run([str(exe), "-class", f"{testdir.name}.{klass}"], cwd=REPO,
                           capture_output=True, text=True, encoding="utf-8", timeout=600)
        red = tag in r.stdout
        print(label, "RED" if red else "GREEN(假绿!)", r.returncode)
        if not red: problems += 1
    finally:
        io.open(source, "w", encoding="utf-8", newline="").write(original)
        build(testdir)

print("problems=", problems)
sys.exit(1 if problems else 0)
