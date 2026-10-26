"""`C179` 的变异测试（`EntryPatcher` 换组配置时把数据读成行 ＋ `EntryDocument.TryRows`）。

模板照 §135–§139 那五份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。

六条，每条打一条通道：

  M1  转换整个删掉（回到 `C179` 之前：往组里插入时把替换进来的子行当空的）
  M2  闸门放宽成"除非明确不是组"（非组行的对象数组也被读成行）
  M3  闸门只看**改之前**的 group（把普通行提升成组的那一支漏掉）
  M4  `TryRows` 的宽容位翻成严格（补丁行多一个键就整段放弃）
  M5  `TryRows` 把 `FormatException` 抛回去（往 `EntryPatcher` 的"从不因数据抛异常"上破口）
  M6  转换完顺手把新行也丢进索引（后一层补丁"打到了"上游打不到的子行）

两条刻意的取舍：

  - **不给 `TryRows` 开头那句短路写变异**：它只是快路径。去掉之后
    `List<EntryOptions>` / `EntryOptions[]` 都走 `ParseRows`，要么抛被吞、要么交回原实例，
    **两条路径最终都交回同一个实例**——一个红不了的变异。这跟 §139 那条"`Resolve` 是否规范化"
    同源：红不了不说明代码没问题，只说明判据读的东西不在那一层。
  - **M2 用 `is not false` 而不是 `if (true)`**：后者是编译期常量，`else` 分支会触发
    `CS0162`，"警告即错误"把变异变成 `BUILD-FAILED`——那是既不是红也不是绿（§139 M4 踩过）。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
CONFIG = REPO / "src" / "Dsh.Config"
TEST = REPO / "test" / "Dsh.Config.Tests" / "Dsh.Config.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-group-config-rows-pristine")
LOCK = PRISTINE.parent / "mut-group-config-rows.lock"

PATCHER = "EntryPatcher.cs"
DOCUMENT = "EntryDocument.cs"

MUTATIONS = [
    (
        "M1 转换整个删掉",
        PATCHER,
        "        if (group is true)\n"
        "        {\n"
        "            config = EntryDocument.TryRows(config) ?? config;\n"
        "        }\n"
        "\n",
        "",
        ["Apply_WhenALaterInsertTargetsAGroupWhoseConfigAPatchReplaced_ShouldKeepTheReplacedRows"],
    ),
    (
        "M2 闸门放宽成 is not false",
        PATCHER,
        "        if (group is true)\n",
        "        if (group is not false)\n",
        ["Apply_WhenAPatchReplacesANonGroupConfigWithRowShapedData_ShouldKeepItOpaque"],
    ),
    (
        "M3 闸门只看改之前的 group",
        PATCHER,
        "        if (group is true)\n",
        "        if (target.IsGroup)\n",
        ["Apply_WhenAPatchPromotesARowToAGroup_ShouldReadItsConfigAsRows"],
    ),
    (
        "M4 宽容位翻成严格",
        DOCUMENT,
        "            return ParseRows(raw, prefix: null, allowUnknownKeys: true);\n",
        "            return ParseRows(raw, prefix: null, allowUnknownKeys: false);\n",
        ["Apply_WhenAPatchedGroupChildHasAnUnknownKey_ShouldStillReadItAsARow"],
    ),
    (
        "M5 把 FormatException 抛回去",
        DOCUMENT,
        "        catch (FormatException)\n"
        "        {\n"
        "            // 元素不是映射（`[1, 2]` / `[\"a\"]`）、或者某个已知键的类型不对。\n",
        "        catch (IOException)\n"
        "        {\n"
        "            // 元素不是映射（`[1, 2]` / `[\"a\"]`）、或者某个已知键的类型不对。\n",
        ["Apply_WhenAPatchReplacesAGroupConfigWithNonRowData_ShouldKeepItVerbatim"],
    ),
    (
        "M6 转换完也顺手进索引",
        PATCHER,
        "            Intercept = overrides.Intercept.HasValue ? overrides.Intercept.Value : target.Intercept,\n"
        "        };\n"
        "    }\n",
        "            Intercept = overrides.Intercept.HasValue ? overrides.Intercept.Value : target.Intercept,\n"
        "        };\n"
        "\n"
        "        if (slot.Value.Config is IList<EntryOptions> added)\n"
        "        {\n"
        "            IndexRange(added, 0, index);\n"
        "        }\n"
        "    }\n",
        ["Apply_WhenAPatchReplacesAGroupConfigWithRows_ShouldNotIndexThem"],
    ),
]


def run(cmd, timeout=None):
    try:
        done = subprocess.run(
            cmd,
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        for image in ("Dsh.Config.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def pairs_of(old, new):
    olds = old if isinstance(old, tuple) else (old,)
    news = new if isinstance(new, tuple) else (new,)
    if len(olds) != len(news):
        raise SystemExit("mutation has mismatched edit counts")
    return list(zip(olds, news))


def snapshot():
    if PRISTINE.exists():
        for path in PRISTINE.glob("*.cs"):
            target = CONFIG / path.name
            if target.exists():
                shutil.copyfile(path, target)
                os.utime(target, None)
    else:
        PRISTINE.mkdir(parents=True)
    for path in CONFIG.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = CONFIG / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and "Dsh.Config.Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def main():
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


def run_all():
    for image in ("Dsh.Config.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return 4

    verdicts = []
    for label, filename, old, new, expected in MUTATIONS:
        restore()
        target = CONFIG / filename
        text = target.read_text(encoding="utf-8")

        edits = pairs_of(old, new)
        counts = [text.count(o) for o, _ in edits]
        if any(c != 1 for c in counts):
            print(f"{label}: INVALID -- fragment occurs {counts} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        mutated = text
        for one_old, one_new in edits:
            mutated = mutated.replace(one_old, one_new, 1)
        target.write_text(mutated, encoding="utf-8")

        code, out = run(["dotnet", "build", str(TEST), "--nologo"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"], timeout=240)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
