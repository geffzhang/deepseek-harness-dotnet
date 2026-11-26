r"""§662 定向变异：fs 观测策略的判据都能红。

M1 在场观测退化成"创建"；M2 "没读过就不许编辑"那道闸失效；
M3 确认缺席不再拒绝编辑；M4 忽略 actor 身份（所有调用共用一个 owner）；
M5 写意图不再占住单槽（调了 next()）。

**没有 M6**：那把锁去掉之后 8×400 并发下内层字典没被撕开（实测 `red=[]`）——
并发判据 T2287 因此**不进变异预期集**，它是"粗粒度不崩"的冒烟判据，不是有牙的那一类。
上游是 JS 单线程，这个 hazard 是本仓自己的；锁按构造正确保留，但不假装它被判据钉住了。

`ObservedStateGate.Clear()` 没有变异：新 apply 造的本来就是新 gate，
"清表真的跑了"与"换了实例"在观察面上同形（判据 T2285 的注释里如实记了）。
"""

from __future__ import annotations

import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches, baseline_ok as check_baseline, build_source_only,
    count_test_methods, install_output, locate_output,
)

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"policy": REPO / "src/Dsh.Fs.ObservationPolicy/ObservationPolicy.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Fs.ObservationPolicy/Dsh.Fs.ObservationPolicy.csproj"
TEST_PROJECT = REPO / "test/Dsh.Fs.ObservationPolicy.Tests/Dsh.Fs.ObservationPolicy.Tests.csproj"
EXE = REPO / "test/Dsh.Fs.ObservationPolicy.Tests/bin/Debug/net11.0/Dsh.Fs.ObservationPolicy.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Fs.ObservationPolicy.Tests/bin/Debug/net11.0"
TEST_FILES = [REPO / "test/Dsh.Fs.ObservationPolicy.Tests/FsObservationPolicyTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Fs\.ObservationPolicy\.Tests\.FsObservationPolicyTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
    "T2264RegistersNoServiceAndNeedsNone": "T2264",
    "T2265MountsWithNoInjectAndTheListenerIsLiveImmediately": "T2265",
    "T2266AnUnobservedTargetDecidesCreateIfAbsent": "T2266",
    "T2267ANoOwnerActorDecidesCreateIfAbsent": "T2267",
    "T2268AnActorWithNoSessionHasNoOwner": "T2268",
    "T2269AnObservedTargetDecidesReplaceIfVersion": "T2269",
    "T2270ATargetObservedAbsentDecidesCreateIfAbsent": "T2270",
    "T2271RejectsAnUnreadEditWithFsNotObserved": "T2271",
    "T2272RejectsAnEditWithNoOwner": "T2272",
    "T2273RejectsAnEditWhoseActorHasNoSession": "T2273",
    "T2274ReturnsTheObservedVersionAsTheCasBasis": "T2274",
    "T2275RejectsEditingATargetObservedAbsentWithFsNotFound": "T2275",
    "T2276AReadObservationAuthorizesAnInPlaceWriteAtThatVersion": "T2276",
    "T2277AWriteObservationRefreshesTheBasisSoTheNextEditNeedsNoReread": "T2277",
    "T2278ANoOwnerObservationRecordsNothing": "T2278",
    "T2279SupportsPresentAbsentPresentTransitionsForOneOwner": "T2279",
    "T2280ObservingAsOneOwnerDoesNotGrantAnotherEditAuthority": "T2280",
    "T2281EachOwnerRecordsItsOwnObservedVersionIndependently": "T2281",
    "T2282FullyDecidesTheSlotWithoutCallingNext": "T2282",
    "T2283ASecondEditDeciderRegisteredAfterIsNotReached": "T2283",
    "T2284ASecondWriteDeciderRegisteredAfterIsNotReached": "T2284",
    "T2285AFreshPluginAfterDisposalStartsWithNoInheritedState": "T2285",
    "T2286NoListenersRemainAfterDisposal": "T2286",
    "T2287ConcurrentAccessToOneOwnersTableKeepsItIntact": "T2287",
}

# M1：在场观测退化成"创建"——T2269/T2276/T2279/T2281。
WRITE_PRESENT = """        return prior is FsObservation.Present present
            ? new FsWriteIntent.ReplaceIfVersion(present.Version)
            : FsWriteIntent.CreateIfAbsent.Instance;"""
WRITE_PRESENT_OFF = """        // 变异 M1：看过也当没看过（永远盲创建）。
        _ = prior;
        return FsWriteIntent.CreateIfAbsent.Instance;"""
# M2："没读过就不许编辑"那道闸失效——T2271/T2272/T2273/T2278/T2280/T2285。
EDIT_GUARD = r"""        if (owner is null || prior is null)
        {
            throw new FsError(
                $"edit requires reading \"{target.DisplayPath}\" first",
                FsErrorCodes.NotObserved);
        }

        return prior is FsObservation.Absent
            ? throw new FsError(
                $"cannot edit \"{target.DisplayPath}\": not found",
                FsErrorCodes.NotFound)
            : new FsVersionGuard(((FsObservation.Present)prior).Version);"""
EDIT_GUARD_OFF = """        // 变异 M2：不再要求先观测，也不再区分"缺席"（失败形态退化成通用异常）。
        _ = owner;

        return new FsVersionGuard(((FsObservation.Present?)prior)?.Version
            ?? throw new InvalidOperationException("no prior observation"));"""
# M3：确认缺席不再拒绝编辑——T2275/T2279。
EDIT_ABSENT = """        return prior is FsObservation.Absent
            ? throw new FsError(
                $"cannot edit \\"{target.DisplayPath}\\": not found",
                FsErrorCodes.NotFound)
            : new FsVersionGuard(((FsObservation.Present)prior).Version);"""
EDIT_ABSENT_OFF = """        // 变异 M3：缺席也照样给守卫。
        return new FsVersionGuard(((FsObservation.Present)prior).Version);"""
# M4：忽略 actor 身份（所有调用共用一个 owner）——T2278/T2280/T2281。
OWNER = """    private static object? Owner(object? actor) =>
        (actor as IFsObservationActor)?.AgentSession;"""
OWNER_OFF = """    // 变异 M4：忽略 actor 身份，全部折叠成一个全局 owner。
    private static readonly object SharedOwner = new();

    private static object? Owner(object? actor) => SharedOwner;"""
# M5：写意图不再占住单槽（调了 next()）——T2282/T2284。
WRITE_LISTENER = """        _ = ctx.On(FsEvents.WriteIntent, args =>
            args is [FsTarget target, var actor, ..]
                ? gate.WriteIntent(target, actor)
                : throw Malformed(FsEvents.WriteIntent));"""
WRITE_LISTENER_OFF = """        // 变异 M5：先推进下一跳，再给出自己的决定（单槽被让出去了）。
        _ = ctx.On(FsEvents.WriteIntent, args =>
        {
            if (args is not [FsTarget target, var actor, var next])
            {
                throw Malformed(FsEvents.WriteIntent);
            }

            _ = ((Func<object?>)next!)();
            return gate.WriteIntent(target, actor);
        });"""
# M6：去掉那把锁——T2287（并发判据；失败模式不稳定，见其注释）。
LOCK = """    private readonly Lock _gate = new();"""
LOCK_OFF = """    // 变异 M6：不再串行化内层字典的访问。
    private readonly object _gate = new();"""

MUTATIONS = [
    ("M1", "policy", WRITE_PRESENT, WRITE_PRESENT_OFF, {"T2269", "T2276", "T2279", "T2281"}),
    # M2 把"先观测"这道闸整个拿掉，失败形态退化成 InvalidOperationException：
    # 凡是断言"抛 FsError"的那些判据全红（含缺席那条，因为它也不再是 FS_NOT_FOUND）。
    ("M2", "policy", EDIT_GUARD, EDIT_GUARD_OFF,
     {"T2271", "T2272", "T2273", "T2275", "T2278", "T2279", "T2280", "T2285"}),
    ("M3", "policy", EDIT_ABSENT, EDIT_ABSENT_OFF, {"T2275", "T2279"}),
    ("M4", "policy", OWNER, OWNER_OFF, {"T2278", "T2280", "T2281"}),
    ("M5", "policy", WRITE_LISTENER, WRITE_LISTENER_OFF, {"T2282", "T2284"}),
]


def build():
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Fs.ObservationPolicy"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


def wait_writable(path, attempts=40):
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(path)


def run_all():
    try:
        proc = subprocess.run([str(EXE)], cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=180)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output):
    return {TAGS[m.rsplit(".", 1)[-1]] for m in FAIL_RE.findall(output)
            if m.rsplit(".", 1)[-1] in TAGS}


def read(path):
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path, text):
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError:
            time.sleep(0.25 * (attempt + 1))
    raise RuntimeError("write failed")


def main():
    originals = {key: read(path) for key, path in SOURCES.items()}
    problems = assert_tag_table_matches(TAGS, TEST_FILES, method_pattern=METHOD_PATTERN)
    if problems:
        for problem in problems:
            print("TAGS:", problem)
        return 2
    only = None
    if len(sys.argv) > 2 and sys.argv[1] == "--only":
        only = sys.argv[2]
    if "--check" in sys.argv:
        bad = 0
        for label, key, anchor, _r, _e in MUTATIONS:
            if only and label != only:
                continue
            count = originals[key].count(anchor)
            if count != 1:
                print(f"ANCHOR {label}: got {count}")
                bad += 1
        print("ANCHOR CHECK ok" if not bad else f"problems={bad}")
        return 0 if not bad else 2

    rc, out = build()
    if rc != 0:
        print("BASELINE BUILD-FAIL\n" + out[-2000:])
        return 3
    rc, out = run_all()
    ok, issues = check_baseline([out], EXPECTED_TEST_COUNT, label="baseline")
    for issue in issues:
        print("BASELINE", issue)
    if rc != 0 or not ok:
        print(f"BASELINE FAILED rc={rc} expected={EXPECTED_TEST_COUNT}")
        return 3
    print(f"BASELINE ok expected={EXPECTED_TEST_COUNT}")

    failures = 0
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only and label != only:
            continue
        path = SOURCES[key]
        mutated = originals[key].replace(anchor, replacement)
        assert mutated != originals[key]
        print(f"-- {label} --")
        try:
            wait_writable(path)
            write(path, mutated)
            rc, out = build()
            if rc != 0:
                print(f"{label}: BUILD FAILED\n{out[-3000:]}")
                failures += 1
                continue
            rc, out = run_all()
            if rc != 0:
                print(f"{label}: RUN FAILED\n{out[-3000:]}")
                failures += 1
                continue
            observed = reds(out)
            verdict = "ok" if observed == expected else "MISMATCH"
            print(f"{label}: red={sorted(observed)} expected={sorted(expected)} {verdict}")
            if observed != expected:
                print(f"  missing={sorted(expected - observed)} extra={sorted(observed - expected)}")
                print(out[-3000:])
                failures += 1
        finally:
            wait_writable(path)
            write(path, originals[key])
    rc, out = build()
    if rc != 0:
        print("RESTORE BUILD FAILED")
        return 4
    print(f"MUTATION DONE problems={failures}")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
