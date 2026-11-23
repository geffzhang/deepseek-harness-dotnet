"""把实测报数（`report_196.py` 的口径）与 `11-test-baseline.md` 的逐工程表**逐位对撞**。

为什么要一个独立脚本：教训 24 —— "合计对不上"的第一问是"我的解析器抓了几行"，
不是"账本错了"。所以本脚本先打「抓到几行 vs 表里有几个工程」，一眼可分；
再逐位比条数。**不许用手工相加当验算。**

用法：
    python porting/scripts/compare_baseline_196.py <log.tsv> [baseline.md]
"""

import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

LOG = Path(sys.argv[1] if len(sys.argv) > 1 else "/tmp/dsh-tests-exe-70.log")
BASELINE = Path(sys.argv[2] if len(sys.argv) > 2 else "porting/11-test-baseline.md")

ZH = re.compile(
    r"已通过!\s*-\s*失败:\s*(?P<failed>\d+)，通过:\s*(?P<passed>\d+)，"
    r"已跳过:\s*(?P<skipped>\d+)，总计:\s*(?P<total>\d+)")
ZH_FAIL = re.compile(
    r"失败!\s*-\s*失败:\s*(?P<failed>\d+)，通过:\s*(?P<passed>\d+)，"
    r"已跳过:\s*(?P<skipped>\d+)，总计:\s*(?P<total>\d+)")
# ⚠️ **行首锚定**（§592）。真实汇总行的形状是
#     `   Dsh.Acp.Tests  Total: 72, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0, Time: 0.3s`
# 所以要求 `Total:` 之前是「行首 + 缩进 + 工程名 + 空白」。
#
# 不加锚定的话，一条**判据的失败消息**（`Expected: Total: 99, Errors: 0, Failed: 0, Skipped: 0`）
# 会先被匹配 ⇒ `passed = 99 - failed - skipped - errors` 虚高，而报出来的现象是
# "这个工程的条数对不上基线"——**排查方向会指向代码，真正的原因是读错了一行**。
EN = re.compile(
    r"^\s*[^\s:]+\s+Total:\s*(?P<total>\d+),\s*Errors:\s*(?P<errors>\d+),"
    r"\s*Failed:\s*(?P<failed>\d+),\s*Skipped:\s*(?P<skipped>\d+)",
    re.M)


def parse_log(path):
    rows, problems = {}, []
    for raw in path.read_text(encoding="utf-8", errors="replace").splitlines():
        parts = raw.split("\t")
        if len(parts) != 3:
            continue
        name, elapsed, line = parts
        elapsed = int(elapsed) if elapsed.isdigit() else -1
        match = ZH.search(line) or ZH_FAIL.search(line)
        if match:
            data = match.groupdict()
            rows[name] = {
                "passed": int(data["passed"]),
                "skipped": int(data["skipped"]),
                "failed": int(data["failed"]),
                "total": int(data["total"]),
                "elapsed": elapsed,
                "capped": "AT-CAP" in line,
            }
            continue
        english = EN.search(line)
        if english:
            data = english.groupdict()
            errors, failed = int(data["errors"]), int(data["failed"])
            skipped, total = int(data["skipped"]), int(data["total"])
            rows[name] = {
                "passed": total - failed - skipped - errors,
                "skipped": skipped,
                "failed": failed + errors,
                "total": total,
                "elapsed": elapsed,
                "capped": "AT-CAP" in line,
            }
            continue
        problems.append(f"{name}: {line.strip()[:60]}")
    return rows, problems


ROW = re.compile(r"^\|\s*(\d+|—)\s*\|\s*(\d+|—)\s*\|\s*`(?P<name>Dsh\.[A-Za-z0-9.]+)`")


def parse_baseline(path):
    rows = {}
    for line in path.read_text(encoding="utf-8").splitlines():
        match = ROW.match(line)
        if not match:
            continue
        passed, skipped = match.group(1), match.group(2)
        if passed == "—":
            continue
        # ⚠️ 表是**按新→旧追加**的：每落一片就在表头加一行，同名工程（例如
        # `Dsh.AgentLoop.Tests`）因此会出现多次。取**第一行**（最新那片），不能让
        # 后面的旧行覆盖它 —— §243 前一直取到最旧那行，于是第 111 次把
        # "313 → 316" 错报成 "310 → 316"（同一格，但基线数差了一整片）。
        rows.setdefault(match.group("name"), (int(passed), int(skipped)))
    return rows


measured, problems = parse_log(LOG)
baseline = parse_baseline(BASELINE)

print(f"实测抓到的工程（有汇总行）：{len(measured)}")
print(f"基线表里的工程（有数字的）：{len(baseline)}")
print()

missing = sorted(set(baseline) - set(measured))
extra = sorted(set(measured) - set(baseline))
if missing:
    print("⚠️ 实测里没有汇总行的基线工程（按基线处置，需单独重跑）：")
    for name in missing:
        print("    " + name)
if extra:
    print("⚠️ 基线表里没有的实测工程：")
    for name in extra:
        print("    " + name)
print()

diffs = []
for name in sorted(set(measured) & set(baseline)):
    got = measured[name]
    want = baseline[name]
    if (got["passed"], got["skipped"]) != want:
        diffs.append((name, want, got))

if diffs:
    print("‼️ 逐位不一致：")
    for name, want, got in diffs:
        print(f"    {name:42s} 基线 {want[0]:5d}/{want[1]:2d}"
              f"  实测 {got['passed']:5d}/{got['skipped']:2d}  总 {got['total']:4d}")
else:
    print("✅ 所有已测工程逐位一致（对基线的表来说没有意外）。")

# 表内新增 / 变化的条目：把实测结果当作"本表应有的值"列出
print()
print("按实测重抄（基线里有、实测也有的）：")
passed = skipped = failed = 0
for name in sorted(measured):
    row = measured[name]
    passed += row["passed"]
    skipped += row["skipped"]
    failed += row["failed"]
print(f"实测合计（只算取到汇总行的 {len(measured)} 个）："
      f"{passed} 通过 / {skipped} 跳过 / {failed} 失败（总计 {passed + skipped + failed}）")

bp = sum(v[0] for v in baseline.values())
bs = sum(v[1] for v in baseline.values())
print(f"基线逐行相加（{len(baseline)} 个）：{bp} 通过 / {bs} 跳过")

if problems:
    print()
    print("无汇总行的：")
    for problem in problems:
        print("    " + problem)
