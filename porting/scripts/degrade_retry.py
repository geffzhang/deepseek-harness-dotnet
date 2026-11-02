"""把"整份跑挂住"的工程降到有汇总行的最小单位，**每一级都允许重试**，并逐位对撞基线。

用法：python porting/scripts/degrade_retry.py [工程名=基线条数 ...]
      不给参数时默认三个老面孔：`Dsh.Boot.Host.Tests=31` / `Dsh.Llm.Tests=96` / `Dsh.Loader.Tests=78`。

与 `degrade_baseline.py` 的区别（§213 量出来的）：
- **每一级都重试**（默认 3 次）。挂住是**竞态**，不是确定性失败：同一条判据单跑过、
  带上 `-verbose` 也过、整份跑就偶尔挂在它上面 ⇒ 单次尝试会把"能跑出来的数"当成"跑不出来"。
- 类级挂 ⇒ 逐方法级（每方法也重试）；两级都拿不到就**如实报缺失**，不拿基线顶上。
- `-class` 必须是**完整类名**。传命名空间（如 `Dsh.X.Tests`）xunit 一条都不选、
  汇总行是 `Total: 0`，脚本会把"没有失败"读成 GREEN（§212 那次 20 条变异 20 绿就是这么来的）。
  所以这里对 `Total: 0` 有专门的断言：`-class` 级拿不到 > 0 就立刻当"这一级没测到"。

⚠️ 判据只有一条：**逐单位相加等于基线**。对不上就 MISMATCH，不"再算一遍凑上"。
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
    "Dsh.Llm.Tests": 96,
    "Dsh.Loader.Tests": 78,
}
ATTEMPTS = int(os.environ.get("DEGRADE_ATTEMPTS", "3"))
CLASS_TIMEOUT = int(os.environ.get("DEGRADE_CLASS_TIMEOUT", "45"))
METHOD_TIMEOUT = int(os.environ.get("DEGRADE_METHOD_TIMEOUT", "30"))

for argument in sys.argv[1:]:
    if "=" in argument:
        name, _, count = argument.partition("=")
        BASE[name] = int(count)

SUMMARY = re.compile(r"Total: +(\d+), +Errors: +(\d+), +Failed: +(\d+), +Skipped: +(\d+)")


def run(command, timeout):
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
            errors = int(match.group(2))
            failed = int(match.group(3))
            skipped = int(match.group(4))
            if total == 0:
                return None  # `-class` 传成了命名空间：一条都没选，不是"全绿"
            return total - skipped - failed - errors
    return None


def units(exe, flag):
    code, out = run([str(exe), "-list", flag], timeout=90)
    if code != 0:
        return None
    # ⚠️ `-list` 的第一行是启动横幅、行尾带 `\r`；只认「Dsh. 开头且没有空格」的行。
    names = [
        line.strip()
        for line in out.splitlines()
        if line.strip().startswith("Dsh.") and " " not in line.strip()
    ]
    return names or None


def measure(exe, klass=None, method=None, timeout=CLASS_TIMEOUT):
    command = [str(exe)]
    if klass:
        command += ["-class", klass]
    if method:
        command += ["-method", method]
    for attempt in range(1, ATTEMPTS + 1):
        _, out = run(command, timeout)
        value = total_of(out)
        if value is not None:
            return value, attempt
    return None, ATTEMPTS


def degrade(project, expected):
    exe = REPO / "test" / project / "bin" / "Debug" / "net11.0" / f"{project}.exe"
    if not exe.exists():
        print(f"{project}: 找不到 {exe} ⇒ 先构建", flush=True)
        return None
    classes = units(exe, "classes")
    if not classes:
        print(f"{project}: -list classes 拿不到清单 ⇒ 另一类故障", flush=True)
        return None
    print(f"{project}: 类级 {len(classes)} 个（断言 > 0 通过）", flush=True)
    ledger, missing = [], []
    for klass in classes:
        value, tries = measure(exe, klass=klass)
        if value is None:
            methods = units(exe, "methods") or []
            scoped = [m for m in methods if m.startswith(klass + ".")]
            got, lacking = [], []
            for method in scoped:
                inner, inner_tries = measure(exe, method=method, timeout=METHOD_TIMEOUT)
                if inner is None:
                    lacking.append(method)
                else:
                    got.append(inner)
                if inner_tries > 1:
                    print(f"    {method}: 第 {inner_tries} 次才给出汇总行", flush=True)
            value = sum(got) if got and not lacking else None
            print(f"  {klass}: 类级 {tries} 次都挂 ⇒ 逐方法 {len(scoped)} 个 ⇒ "
                  f"{value}（缺 {len(lacking)}）", flush=True)
            for method in lacking:
                print(f"    ‼️ {method}: 逐方法 {ATTEMPTS} 次也拿不到", flush=True)
        else:
            print(f"  {klass}: 类级 ⇒ {value}（第 {tries} 次）", flush=True)
        if value is None:
            missing.append(klass)
        else:
            ledger.append(value)
    got_total = sum(ledger)
    state = "OK" if got_total == expected and not missing else "MISMATCH"
    print(f"{project}: 逐单位相加 = {got_total}（基线 {expected}）⇒ {state}；逐格 {ledger}", flush=True)
    return got_total if state == "OK" else None


def main():
    verdicts = {}
    for project, expected in BASE.items():
        verdicts[project] = degrade(project, expected)
    print("\n===== DEGRADE TABLE =====", flush=True)
    for project, value in verdicts.items():
        print(f"{project}: {value}（基线 {BASE[project]}）", flush=True)
    if all(v is not None for v in verdicts.values()):
        print(f"\n相加 = {sum(verdicts.values())}", flush=True)
        return 0
    return 4


if __name__ == "__main__":
    sys.exit(main())
