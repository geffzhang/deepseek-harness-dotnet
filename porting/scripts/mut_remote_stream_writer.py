r"""§566 定向变异：下行写入器。

只改 src/Dsh.Rpc.Contract/RemoteStreamWriter.cs，只跑 Dsh.Rpc.Tests.exe。

M1 取消不打断挂起的 MoveNext（去掉 WhenAny 的取消竞速）、
M2 空序列不写 end 帧、M3 正常结束写 error 帧、M4 WriteTerminated 不把异常变帧、
M5 收尾不关上行、M6 取消码与失败码混同。

用法：python porting/scripts/mut_remote_stream_writer.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import build_source_only, install_output, locate_output  # noqa: E402

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"w": REPO / "src/Dsh.Rpc.Contract/RemoteStreamWriter.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Rpc.Contract/Dsh.Rpc.Contract.csproj"
EXE = REPO / "test/Dsh.Rpc.Tests/bin/Debug/net11.0/Dsh.Rpc.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Rpc.Tests/bin/Debug/net11.0"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Rpc\.Tests\.RemoteStreamWriterTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "WritesOneItemFramePerValueThenEnds": "T1248",
    "WritesOnlyTheEndFrameForAnEmptyStream": "T1249",
    "EveryFrameCarriesTheStreamId": "T1250",
    "CancellationInterruptsAStreamStuckInMoveNext": "T1251",
    "WriteAsyncSurfacesBusinessFailuresWithoutAFrame": "T1252",
    "WriteTerminatedAsyncTurnsABusinessFailureIntoAnErrorFrame": "T1253",
    "WriteTerminatedAsyncEndsNormallyWhenNothingFails": "T1254",
    "ClosesTheUplinkBeforeDisposingTheIterator": "T1255",
    "ClosesTheUplinkForTheTerminatingWriterOnFailure": "T1256",
    "ClosesTheUplinkForTheTerminatingWriterOnSuccess": "T1258",
    "DefaultFailureSeparatesCancellationFromBusinessFailure": "T1257",
}

# WriteAsync 的取消竞速
RACE_A = """                    if (await Task.WhenAny(move, cancelled.Task).ConfigureAwait(false) != move)
                    {
                        // 取消赢了：不再等那次挂起的 MoveNextAsync（它可能永远不回来）。
                        yield return new DownlinkErrorFrame
                        {
                            StreamId = streamId,
                            Code = RemoteStreamErrorCodes.Cancelled,
                            Message = $"Remote stream '{streamId}' was cancelled",
                        };
                        yield break;
                    }

                    if (!await move.ConfigureAwait(false)) break;"""
RACE_A_OFF = """                    // 变异：忽略取消，死等 MoveNextAsync。
                    if (!await move.ConfigureAwait(false)) break;"""

# 空序列/正常结束的 end 帧（WriteAsync）
END_A = """            yield return new DownlinkEndFrame { StreamId = streamId };
        }
        finally
        {
            // ⚠️ 纪律 3：先关上行，再退方法自己的迭代器。"""
END_A_OFF = """            yield return new DownlinkErrorFrame { StreamId = streamId, Code = "x", Message = "y" };
            _ = 0;
            // 变异：用 error 帧代替 end 帧。
        }
        finally
        {
            // ⚠️ 纪律 3：先关上行，再退方法自己的迭代器。"""

# WriteTerminatedAsync 的异常变帧
TERM = """                    catch (Exception error)
                    {
                        failureFrame = ToErrorFrame(streamId, error, fail);
                    }
                }
                else
                {"""
TERM_OFF = """                    catch (Exception)
                    {
                        failureFrame = null;
                    }
                }
                else
                {"""

# 收尾关上行（WriteAsync 里那处）
UPLINK_A = """            if (onUplinkClose is not null)
            {
                try
                {
                    await onUplinkClose(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 关上行失败不该盖掉真正的流失败——真正的原因已经在 error 帧里了。
                }
            }"""
UPLINK_A_OFF = """            // 变异：不关上行。"""

# DefaultFailure 的两档
FAILURE = """        return error is OperationCanceledException
            ? (RemoteStreamErrorCodes.Cancelled, error.Message)
            : (RemoteStreamErrorCodes.Failed, $"{error.GetType().Name}: {error.Message}");"""
FAILURE_OFF = """        return (RemoteStreamErrorCodes.Failed, error.Message);"""

# WriteTerminatedAsync 那一处的上行关闭。锚点必须含**真正的调用**——
# 只换注释是无效变异（我第一次就写成那样，M7 因此 GREEN，白跑一轮）。
UPLINK_B = """            if (onUplinkClose is not null)
            {
                try
                {
                    await onUplinkClose(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 见 WriteAsync 的同处说明。
                }
            }"""
UPLINK_B_OFF = """            // 变异：不关上行（WriteTerminated 分支）。"""

MUTATIONS = [
    ("M1", "w", RACE_A, RACE_A_OFF, {"T1251"}),
    ("M2", "w", END_A, END_A_OFF, {"T1248", "T1249"}),

    ("M4", "w", TERM, TERM_OFF, {"T1253"}),
    ("M5", "w", UPLINK_A, UPLINK_A_OFF, {"T1255"}),
    ("M7", "w", UPLINK_B, UPLINK_B_OFF, {"T1256", "T1258"}),
    ("M6", "w", FAILURE, FAILURE_OFF, {"T1257"}),
]


def build() -> tuple[int, str]:
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Rpc.Contract"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", "Dsh.Rpc.Tests.RemoteStreamWriterTests"],
            cwd=str(REPO), capture_output=True, text=True,
            # 正常 0.5s；死锁类变异 8s 足够区分。
            encoding="utf-8", errors="replace", timeout=8,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in TAGS:
            tags.add(TAGS[short])
    return tags


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut566_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(1)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 11" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict in ("RED", "CRASH") and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
