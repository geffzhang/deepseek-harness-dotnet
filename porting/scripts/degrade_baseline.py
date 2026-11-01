"""把撞上限的工程按「类 → 方法 → 同一命令第二遍」降到有汇总行的最小单位，并逐位对撞基线。

用法：python porting/scripts/degrade_baseline.py [工程名=基线条数 ...]
      不给参数时默认四个老面孔：`Dsh.Boot.Host.Tests=31` / `Dsh.Cordis.Tests=55` /
      `Dsh.Llm.Tests=96` / `Dsh.Loader.Tests=78`。

⚠️ 这一族五连（§202 记的第五种形态）：整份挂 → 逐类挂 → 逐方法挂 → 重试第二遍就好 →
**给了汇总行、数字小一号**。判据只剩一条：**这一格的数等于基线**。

⚠️ xunit v3 的 `-list` **没有缩进、行尾带 `\\r`**，按"四空格开头"过滤会拿到 0 个类；
每层都要断言单位数 > 0，否则整条链空转还打印得挺像。
"""

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
TMP = Path(os.environ.get("TEMP", r"C:\Windows\Temp"))
BASE = {
    "Dsh.Boot.Host.Tests": 31,
    "Dsh.Cordis.Tests": 55,
    "Dsh.Llm.Tests": 96,
    "Dsh.Loader.Tests": 78,
}
for argument in sys.argv[1:]:
    if "=" in argument:
        name, _, count = argument.partition("=")
        BASE[name] = int(count)

SUMMARY = re.compile(r"Total:\s*(\d+),\s*Errors:\s*(\d+),\s*Failed:\s*(\d+),\s*Skipped:\s*(\d+)")


def run(command, timeout=60):
    raw = TMP / "dsh-degrade-raw.txt"
    with raw.open("wb") as handle:
        try:
            code = subprocess.run(command, cwd=str(REPO), stdout=handle,
                                  stderr=subprocess.STDOUT, timeout=timeout, check=False).returncode
        except subprocess.TimeoutExpired:
            return 124, raw.read_text(encoding="utf-8", errors="replace")
    return code, raw.read_text(encoding="utf-8", errors="replace")


def total_of(out):
    for line in out.splitlines():
        match = SUMMARY.search(line)
        if match:
            total = int(match.group(1))
            skipped = int(match.group(4))
            failed = int(match.group(3))
            return total - skipped - failed
    return None


def units(exe, flag):
    code, out = run([str(exe), "-list", flag], timeout=90)
    if code != 0:
        return None
    # ⚠️ `-list` 的输出里**第一行是启动横幅**（`xUnit.net v3 In-Process Runner …`），
    # 行尾还带 `\r`。按"四空格开头"过滤会拿到 0 个，按"原样收"会把横幅当成一个类名。
    # 只认「Dsh. 开头且没有空格」的行。
    names = [
        line.strip()
        for line in out.splitlines()
        if line.strip().startswith("Dsh.") and " " not in line.strip()
    ]
    return names or None


def measure(exe, klass=None, method=None):
    command = [str(exe)]
    if klass:
        command += ["-class", klass]
    if method:
        command += ["-method", method]
    for attempt in (1, 2):  # 每个单位最多两次（§199）
        code, out = run(command)
        value = total_of(out)
        if value is not None:
            return value
    return None


def degrade(project, expected):
    exe = REPO / "test" / project / "bin" / "Debug" / "net11.0" / f"{project}.exe"
    classes = units(exe, "classes")
    if not classes:
        print(f"{project}: -list classes 拿不到清单 ⇒ 另一类故障", flush=True)
        return None
    print(f"{project}: 类级 {len(classes)} 个（断言 > 0 通过）", flush=True)
    ledger, missing = [], []
    for klass in classes:
        value = measure(exe, klass=klass)
        print(f"  {klass}: 类级 ⇒ {value}", flush=True)
        if value is None:
            methods = units(exe, "methods") or []
            scoped = [m for m in methods if m.startswith(klass + ".")]
            got = []
            for method in scoped:
                inner = measure(exe, method=method)
                if inner is None:
                    print(f"  {method}: 逐方法也拿不到", flush=True)
                else:
                    got.append(inner)
            value = sum(got) if got else None
            print(f"  {klass}: 类级挂 ⇒ 逐方法 {len(scoped)} 个 ⇒ {value}", flush=True)
        if value is None:
            missing.append(klass)
        else:
            ledger.append(value)
    got = sum(ledger)
    state = "OK" if got == expected and not missing else "MISMATCH"
    print(f"{project}: 逐单位相加 = {got}（基线 {expected}）⇒ {state}；逐格 {ledger}", flush=True)
    return got if state == "OK" else None


def main():
    verdicts = {}
    for project, expected in BASE.items():
        verdicts[project] = degrade(project, expected)
    print("\n===== DEGRADE TABLE =====", flush=True)
    for project, value in verdicts.items():
        print(f"{project}: {value}（基线 {BASE[project]}）", flush=True)
    if all(v is not None for v in verdicts.values()):
        print(f"\n四格相加 = {sum(verdicts.values())}", flush=True)
        return 0
    return 4


if __name__ == "__main__":
    sys.exit(main())
