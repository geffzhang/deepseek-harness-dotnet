"""逐工程**直接跑 exe** 的报数器（§192 教训 22：`dotnet test` 的收尾会挂，直接跑不会）。

为什么要新写一个：`run-tests-range.sh` 走 `dotnet test --no-build`，收尾那一段会挂（实测 100 秒
只报 54，而同一个二进制直接跑 2.2 秒 55）。这里改成：
1. 从 `test/*/bin/Debug/net11.0/*.Tests.exe` 找可执行文件（**不**按 csproj 猜名字，夹具 exe 也在其中）；
2. `cwd` 钉在**仓库根**（§195 教训 ⑤：同一个 exe 从 bin 目录跑会停在 `Starting:`）；
3. 每个工程一个硬上限，超时就 `taskkill` 并记 `TIMEOUT`；耗时逼近上限记 `AT-CAP`；
4. 结果写 TSV（`工程名<TAB>耗时<TAB>汇总行`），**追加**，与 `run-tests-range.sh` 同格式，
   于是 `report_196.py` 两种来源都能读。

用法：python porting/scripts/run_tests_exe_196.py [LOG] [CAP_SECONDS]
"""

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
LOG = Path(sys.argv[1] if len(sys.argv) > 1 else Path(r"C:\Windows\Temp\dsh-tests-exe.log"))
CAP = int(sys.argv[2]) if len(sys.argv) > 2 else 120

SUMMARY = re.compile(
    r"(已通过!\s*-\s*失败:|失败!\s*-\s*失败:|Total:\s*\d+,\s*Errors:)")


def require_buildable() -> None:
    """确认整棵树能编译；不能编译就退出，**不产出任何测试数字**。

    ⚠️ **为什么这一步必须有**（§608 的教训）。本脚本只跑已有的 exe，
    它**不知道**源码是否编译得通过。于是"源码有编译错误、但 exe 是上一次成功构建的"
    会让它报出一份**全绿的报告**。

    这不是假设：§608 因为 `CommandId` 迁移后漏了一处 `using`，整仓 9 个编译错误，
    而本脚本仍然报 **8080 通过 / 0 失败**。同一件事在 §604 已经发生过一次
    （那时是单个工程，这次的面积是整个仓库）。

    **宁可没有报告，也不要一份让人以为"都好了"的报告。**
    """
    result = subprocess.run(
        ["dotnet", "build", "Dsh.slnx", "-c", "Debug", "--nologo", "-v", "q"],
        cwd=str(REPO),
        capture_output=True,
        text=True,
    )
    if result.returncode == 0:
        return

    print("!! the tree does not build; refusing to report test numbers", file=sys.stderr)
    # 只打错误行，避免把整份 MSBuild 日志倒出来。
    for line in (result.stdout + result.stderr).splitlines():
        if "error" in line:
            print("   " + line.strip(), file=sys.stderr)
    raise SystemExit(2)

# **红格要留原始输出**（§228 的教训）：本脚本只把汇总行写进 TSV，于是 `Failed: 1` 那一格
# 事后**再也查不到是哪条判据**——第 96 次整份的 `Dsh.Boot.AppBoot.Tests` 就这样丢的
# （原始输出被下一个工程覆盖，只能看到 `Failed: 1`，连判据名都没有，A/B 无从做起）。
FAILED = re.compile(r"Failed:\s*[1-9]")

# ⚠️ 只跑**本工程自己**的那个 exe：输出目录里还躺着被引用的夹具 exe 与 `Dsh.Cli` 的宿主，
# 拿 `test/*/bin/**/*.exe` 直接跑会把 `Dsh.Cli.exe` 当成测试启动（实测 80 个 vs 42 个）。
runners = sorted(
    path for path in REPO.glob("test/*/bin/Debug/net11.0/*.exe")
    if path.stem == path.parents[3].name)
print(f"{len(runners)} 个 exe，上限 {CAP} 秒/个，cwd={REPO}", flush=True)

TMP = Path(os.environ.get("TEMP", r"C://Windows//Temp")) / "dsh-run70-raw.txt"

# ⚠️ 先证明这棵树能编译，否则一枚旧二进制会让整份报告假绿（见函数文档）。
require_buildable()

with LOG.open("a", encoding="utf-8", newline="\n") as sink:
    for runner in runners:
        name = runner.parents[3].name  # test/<project>/bin/Debug/net11.0/x.exe
        started = time.monotonic()
        # ⚠️ **不接管道**（教训 19/22）：挂了的时候子进程还持有写端，`capture_output` 会一直等
        # 到所有继承管道的孙进程退出 ⇒ 超时形同虚设。改成文件重定向，读的是文件。
        with TMP.open("wb") as raw:
            try:
                done = subprocess.run([str(runner)], cwd=str(REPO), stdout=raw,
                                      stderr=subprocess.STDOUT, timeout=CAP)
                status = done.returncode
            except subprocess.TimeoutExpired:
                # 要按**这个 exe 自己的名字**杀：写死几个工程名在别的工程上等于没杀。
                subprocess.run(["taskkill", "/F", "/IM", runner.name], capture_output=True)
                status = 124

        elapsed = int(time.monotonic() - started)
        output = TMP.read_text(encoding="utf-8", errors="replace")
        lines = [line.strip() for line in output.splitlines() if SUMMARY.search(line)]
        if lines:
            line = lines[-1]
            if status == 124 or elapsed >= CAP - 2:
                line += "  \u26a0\ufe0fAT-CAP"
        else:
            line = "TIMEOUT" if status == 124 else f"NO-SUMMARY(exit={status})"

        sink.write(f"{name}\t{elapsed}\t{line}\n")
        sink.flush()
        print(f"{name}\t{elapsed}s\t{line[:100]}", flush=True)

        # 红/挂的那一格把**原始输出**另存一份（见文件头 `FAILED` 的理由）。
        if status == 124 or FAILED.search(line):
            (TMP.parent / f"dsh-red-{name}.txt").write_text(output, encoding="utf-8")

print("done", flush=True)
