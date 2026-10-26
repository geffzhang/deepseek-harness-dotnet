"""§135 的变异测试脚本（B4.1b `src/Dsh.Boot.Cmdline`）；也是后续批次抄的模板。

为什么不只是"跑十次 dotnet test"：这一批有两条被脚本本身骗过的记录（§135 第三节）。
三条硬要求已经编进代码，抄这个文件时不要省：

  1. 开跑前建 pristine 快照**并校验基线全绿**——基线是红的，十条结果全是零信息；
  2. 还原用**整文件复制**，不要"反向字符串替换"（M10 的逆操作是把 `stdin.OffEnd(OnEnd)`
     换成 `_ = OnEnd;` —— 方法组赋给弃元 → CS8183，十条全死在同一行）；
  3. 还原后**把 mtime 推到新的**（`os.utime`）——`copy2` 保留旧 mtime 会让 MSBuild 跳过编译，
     "还原后仍红"其实是上一次变异的二进制。

片段出现次数 ≠ 1 记 INVALID，不许当成"变异没引起红灯"。

用法：`python porting/scripts/mutate_boot_cmdline.py [M1 M2 …]`（省略则跑全部）。

原英文说明保留在下面（它记的是当时那两条惨案的现场）：

Discipline learned from the previous broken run:
  1. verify a clean baseline build FIRST; abort if it is red (a broken base makes
     every mutation "fail to build", which reads as ten findings and is worth zero);
  2. restore by copying a pristine snapshot of the whole source dir, never by
     inverting the string edit (the inverse of M10 once left `_ = OnEnd;` behind,
     a method group assigned to a discard => CS8183, and all ten mutations then
     died on the same line);
  3. every fragment must occur exactly once, otherwise the mutation is INVALID
     rather than silently a no-op.
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.Cmdline"
TEST = REPO / "test" / "Dsh.Boot.Cmdline.Tests" / "Dsh.Boot.Cmdline.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-boot-pristine")

CMDLINE = "Cmdline.cs"
HOST = "CmdlineHost.cs"

MUTATIONS = [
    (
        "M1 快照改成与调用方共享的引用（不复制）",
        HOST,
        "        var copy = new string[args.Count];\n"
        "        for (var index = 0; index < args.Count; index++)\n"
        "        {\n"
        "            copy[index] = args[index];\n"
        "        }\n"
        "\n"
        "        _snapshot = Array.AsReadOnly(copy);\n",
        "        _snapshot = args;\n",
        ["TheSnapshotIgnoresALaterMutationOfTheHostsList"],
    ),
    (
        "M2 快照直接返回裸数组",
        HOST,
        "        _snapshot = Array.AsReadOnly(copy);\n",
        "        _snapshot = copy;\n",
        ["TheSnapshotCannotBeMutatedThroughACast"],
    ),
    (
        "M3 吞掉非退出异常",
        CMDLINE,
        "        catch (AppExitRequestedException requested)\n"
        "        {\n"
        "            exit(requested.Code);\n"
        "        }\n",
        "        catch (AppExitRequestedException requested)\n"
        "        {\n"
        "            exit(requested.Code);\n"
        "        }\n"
        "        catch (Exception)\n"
        "        {\n"
        "            return;\n"
        "        }\n",
        ["AFailureThatIsNotAnExitRequestIsRethrown"],
    ),
    (
        "M4 去掉「要有动作」的前置检查",
        CMDLINE,
        "        if (!program.HasAction)\n"
        "        {\n"
        "            throw new InvalidOperationException(\n"
        '                $"{program.Name}: no command in the program declares an action; parseCmdline runs "\n'
        '                + "the invoked command\'s action on a successful parse, and app code there publishes its service");\n'
        "        }\n"
        "\n",
        "",
        ["AProgramWithoutAnActionIsRefusedBeforeItParsesAnything"],
    ),
    (
        "M5 缺服务时不报错、直接返回",
        CMDLINE,
        "        if (args is null || exit is null)\n"
        "        {\n"
        "            throw new InvalidOperationException(\n"
        '                $"{program.Name}: the launcher must provide ctx.cmdlineArgs and ctx.appExit before the tree mounts");\n'
        "        }\n",
        "        if (args is null || exit is null)\n"
        "        {\n"
        "            return;\n"
        "        }\n",
        ["ParseFailsLoudWithoutTheLauncherValues"],
    ),
    (
        "M6 EOF 到了就退，不等启动提交",
        CMDLINE,
        "            cancelReady = ready.OnReady(() => exit(0));\n",
        "            cancelReady = NoopDisposable.Instance;\n"
        "            exit(0);\n",
        ["ExitWaitsForTheLauncherToCommitStartup"],
    ),
    (
        "M7 不做「已经结束」的延迟检查",
        CMDLINE,
        "        if (stdin.ReadableEnded)\n"
        "        {\n"
        "            CmdlineInternals.Schedule(OnEnd);\n"
        "        }\n",
        "",
        ["AnAlreadyEndedStreamIsCaughtByTheDeferredCheck"],
    ),
    (
        "M8 拆卸后仍然认迟到的 EOF",
        CMDLINE,
        "                active = false;\n"
        "                cancelReady.Dispose();\n",
        "                cancelReady.Dispose();\n",
        ["DisposalBeforeTheDeferredCheckWins"],
    ),
    (
        "M9 不挡重复 EOF",
        CMDLINE,
        "            ended = true;\n",
        "            ended = false;\n",
        ["ASingleEofRequestsExitOnlyOnce"],
    ),
    (
        "M10 拆卸时不摘监听器",
        CMDLINE,
        "                cancelReady.Dispose();\n"
        "                stdin.OffEnd(OnEnd);\n",
        "                cancelReady.Dispose();\n",
        ["EofRequestsExitZeroAndDisposalStopsListening"],
    ),
]


def run(cmd):
    done = subprocess.run(
        cmd,
        cwd=str(REPO),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def run_test():
    return run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])


def snapshot():
    # 上一轮如果说被中途打断，工作树里可能留着半截变异；而 pristine 当初是在
    # "基线 25/25 全绿"之后才建的，所以先由它把工作树复原，再重新建快照。
    if PRISTINE.exists():
        for path in PRISTINE.glob("*.cs"):
            shutil.copy2(path, SRC / path.name)
    else:
        PRISTINE.mkdir(parents=True)
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = SRC / path.name
        shutil.copyfile(path, target)
        # copy2 会保留 pristine 的旧 mtime，于是还原后的 .cs 比 bin/ 里的产物还旧，
        # MSBuild 判定"无需重编"，那句 "RESTORE BUILD: ok" 其实什么都没做，
        # 而紧接着的测试跑的是上一次变异的二进制（实测：还原后仍复现 M10 的红）。
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and "Dsh.Boot.Cmdline.Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def main():
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-4000:], flush=True)
        return 3

    code, out = run_test()
    base_summary = summary(out)
    print(f"BASELINE TEST: {base_summary}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base_summary)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting (mutations on a red base are worth nothing)", flush=True)
        print(out[-4000:], flush=True)
        return 4

    verdicts = []
    wanted = sys.argv[1:]
    selected = [
        item for item in MUTATIONS if not wanted or any(item[0].startswith(w) for w in wanted)
    ]
    print(f"running {len(selected)} of {len(MUTATIONS)} mutations", flush=True)
    for label, filename, old, new, expected in selected:
        restore()
        target = SRC / filename
        text = target.read_text(encoding="utf-8")
        count = text.count(old)
        if count != 1:
            print(f"{label}: INVALID -- fragment occurs {count} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(TEST), "--nologo"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run_test()
        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(
            f"{label}: {state} | summary={summary(out)} | failed={reds} | expected-hit={landed}",
            flush=True,
        )
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run_test()
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:14s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
