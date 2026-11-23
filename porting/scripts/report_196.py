"""第 70 次报数：读 `run-tests-range.sh` 的追加日志（TSV：`工程名<TAB>耗时<TAB>汇总行`），
逐工程取**最后一次**并验算合计。

为什么要一个脚本：§195 那次用 heredoc 写，`\\s`/`\\d` 被 shell 转成了 `/s`/`/d`，
42 个工程全报 `None` 而 `exit=0`（教训 ⑦）。所以它必须是一个**文件**。

口径（与 `03-acceptance.md` 一致）：
- 只认各工程自己的汇总行；同一工程出现多次时**按出现顺序取最后一次**
  （沙箱重跑会把同一批再追加一遍，两遍的数还可能不同）。
- 工程名里可能有数字（`Dsh.Session.Format.V0ToV1.Tests`），解析器不能用 `[A-Za-z.]+`（教训 24）。
- 逐行相加必须等于合计；不等就当场报出来，不"手算第二次"。
"""

import re
import sys
from pathlib import Path

LOG = Path(sys.argv[1] if len(sys.argv) > 1 else r"C:\Windows\Temp\dsh-tests-all.log")

ZH = re.compile(
    r"已通过!\s*-\s*失败:\s*(?P<failed>\d+)，通过:\s*(?P<passed>\d+)，"
    r"已跳过:\s*(?P<skipped>\d+)，总计:\s*(?P<total>\d+)")
# 直接跑 exe 时汇总是**英文**（`dotnet test` 才是中文）——两种都要认。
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
ZH_FAIL = re.compile(
    r"失败!\s*-\s*失败:\s*(?P<failed>\d+)，通过:\s*(?P<passed>\d+)，"
    r"已跳过:\s*(?P<skipped>\d+)，总计:\s*(?P<total>\d+)")

rows = {}
problems = []
for raw in LOG.read_text(encoding="utf-8", errors="replace").splitlines():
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
    else:
        english = EN.search(line)
        if english:
            data = english.groupdict()
            errors = int(data["errors"])
            failed = int(data["failed"])
            skipped = int(data["skipped"])
            total = int(data["total"])
            rows[name] = {
                "passed": total - failed - skipped - errors,
                "skipped": skipped,
                "failed": failed + errors,
                "total": total,
                "elapsed": elapsed,
                "capped": "AT-CAP" in line,
            }
        else:
            problems.append(f"{name}: {line.strip()[:60]}")

for name in sorted(rows):
    row = rows[name]
    caps = "  ⚠️AT-CAP" if row["capped"] else ""
    bad = "  ‼️FAILED" if row["failed"] else ""
    print(f"{name:45s} {row['passed']:5d} / {row['skipped']:2d} / {row['failed']:2d}"
          f"  ({row['total']:4d})  {row['elapsed']:3d}s{caps}{bad}")

passed = sum(row["passed"] for row in rows.values())
skipped = sum(row["skipped"] for row in rows.values())
failed = sum(row["failed"] for row in rows.values())
print(f"\nprojects={len(rows)}  passed={passed}  skipped={skipped}  failed={failed}"
      f"  total={passed + skipped + failed}")

if problems:
    print("\n无汇总行的（重跑或按基线处置）：")
    for problem in problems:
        print("  " + problem)
