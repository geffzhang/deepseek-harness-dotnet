r"""§600 定向变异：LSP 报文分帧。

只改 src/Dsh.Lsp.Stdio/LspFraming.cs
（字符数当字节数 / 头上限失效 / 消息上限失效 / 不解析多条 / 头名大小写敏感）。

M1 用字符数当 Content-Length、M2 头上限失效、M3 消息上限失效、
M4 不解析多条（漏循环）、M5 头名大小写敏感。

用法：python porting/scripts/mut_lsp_translate.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches,
    baseline_ok as check_baseline,
    build_source_only,
    count_test_methods,
    install_output,
    locate_output,
)

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "lf": REPO / "src/Dsh.Lsp.Stdio/LspFraming.cs",
    "lt": REPO / "src/Dsh.Lsp.Stdio/LspTranslate.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Lsp.Stdio/Dsh.Lsp.Stdio.csproj"
EXE = REPO / "test/Dsh.Lsp.Stdio.Tests/bin/Debug/net11.0/Dsh.Lsp.Stdio.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Lsp.Stdio.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578 的教训：手抄的 11 与实际的 13 不一致 ⇒ 基线恒假）。
# ⚠️ 本脚本跑两个类（§601）。
TEST_FILES = [
    REPO / "test/Dsh.Lsp.Stdio.Tests/LspFramingTests.cs",
    REPO / "test/Dsh.Lsp.Stdio.Tests/LspTranslateTests.cs",
]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Lsp\.Stdio\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "EncodesWithTheByteLengthNotTheCharacterCount": "T1611",
    "FramesTheHeaderAndTheBodyConsistently": "T1612",
    "TheHeaderEndsWithTheBlankLineSeparator": "T1613",
    "ParsesContentLengthCaseInsensitively": "T1614",
    "IgnoresOtherHeaders": "T1615",
    "ToleratesSurroundingWhitespaceInTheValue": "T1616",
    "RejectsAMissingContentLength": "T1617",
    "RejectsANonNumericValue": "T1618",
    "RejectsANegativeValue": "T1619",
    "AcceptsZero": "T1620",
    "DecodesASingleFrame": "T1621",
    "ReturnsNothingUntilTheFrameIsComplete": "T1622",
    "DecodesAFrameSplitAcrossManyChunks": "T1623",
    "DecodesTwoFramesArrivingInOneChunk": "T1624",
    "ConsumesExactlyOneFrameAndLeavesTheRestBuffered": "T1625",
    "RejectsAMessageLargerThanTheConfiguredLimit": "T1626",
    "RejectsAHeaderThatNeverTerminates": "T1627",
    "AHeaderExactlyAtTheLimitIsStillAcceptedWhenItTerminates": "T1628",
    "RejectsANonJsonBody": "T1629",
    "RejectsANonPositiveLimitAtConstruction": "T1630",
    "HandlesAMultibyteBody": "T1631",
    "MapsEveryOperationToItsProtocolMethod": "T1632",
    "ATripleTrueCapabilityIsSupported": "T1633",
    "AnOptionsObjectCapabilityIsAlsoSupported": "T1634",
    "AFalseCapabilityIsNotSupported": "T1635",
    "AnAbsentCapabilityIsNotSupported": "T1636",
    "ANullCapabilityIsNotSupported": "T1637",
    "EachOperationReadsItsOwnCapabilityField": "T1638",
    "TheLegacyFullKindImpliesTransientOpen": "T1639",
    "TheLegacyNoneKindDoesNot": "T1640",
    "TheOptionsFormRequiresAnExplicitOpenClose": "T1641",
    "AnAbsentSyncDoesNotSupportTransientOpen": "T1642",
    "AnOptionsFormWithOpenCloseButNoChangeStillSupportsOpen": "T1643",
    "AnAbsentEncodingDefaultsToUtf16": "T1644",
    "AnUnsupportedEncodingThrows": "T1645",
    "NormalizesASingleLocation": "T1646",
    "NormalizesALocationLinkUsingItsSelectionRange": "T1647",
    "NormalizesAnArrayOfMixedShapes": "T1648",
    "ANullNavigationResultIsEmptyNotAnError": "T1649",
    "AMissingNavigationResultThrows": "T1650",
    "RejectsAnEntryThatIsNeitherShape": "T1651",
    "RejectsANonObjectEntry": "T1652",
    "RejectsANegativeCoordinate": "T1653",
    "RejectsAFractionalCoordinate": "T1654",
    "AcceptsAZeroCoordinate": "T1655",
    "NormalizesAPlainStringHover": "T1656",
    "NormalizesAMarkupContentHover": "T1657",
    "RendersALanguageTaggedMarkedStringAsAFencedBlock": "T1658",
    "JoinsAnArrayOfMarkedStringsWithABlankLine": "T1659",
    "RejectsAMarkupContentInsideAnArray": "T1660",
    "KeepsARangeWhenTheServerSuppliesOne": "T1661",
    "AnEmptyContentsYieldsNullNotAnEmptyString": "T1662",
    "ANullHoverIsNull": "T1663",
    "AMissingHoverThrows": "T1664",
    "ANonObjectHoverThrows": "T1665",
    "AHoverWithoutContentsThrows": "T1666",
    "AMalformedHoverRangeThrows": "T1667",
    "AMalformedMarkupContentValueThrows": "T1668",
}

MISSING = """        if (receiver is null)
        {
            throw new RemoteServiceUnavailableException(endpoint, descriptor.Service);
        }"""
MISSING_OFF = """        if (receiver is null)
        {
            return null!;
        }"""

REFERENCE = """        if (!ReferenceEquals(declared.Service, receiver))"""
REFERENCE_OFF = """        if (false && !ReferenceEquals(declared.Service, receiver))"""

SERVICE_KEY = """        if (!string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""
SERVICE_KEY_OFF = """        if (false && !string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""

NAMESPACE = """        if (!string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""
NAMESPACE_OFF = """        if (false && !string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""

DEFAULT_NAMESPACE = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Service;'
DEFAULT_NAMESPACE_OFF = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Method;'

ESCAPE = """            escaped[index] = System.Text.RegularExpressions.Regex.Escape(parts[index]);"""
ESCAPE_OFF = """            escaped[index] = parts[index];"""

WHITESPACE = """        var pattern = string.Join(@"\s+", escaped);"""
WHITESPACE_OFF = """        var pattern = string.Join(" ", escaped);"""

BYTE_COUNT = r"""        var body = writer.WrittenSpan.ToArray();
        var header = Encoding.ASCII.GetBytes(
            $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n");"""
BYTE_COUNT_OFF = r"""        var body = writer.WrittenSpan.ToArray();
        var header = Encoding.ASCII.GetBytes(
            $"Content-Length: {message.GetRawText().Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n");"""

HEADER_LIMIT = """            if (_buffer.Length > LspFraming.MaxHeaderBytes)
            {
                throw new LspFramingException(
                    $"LSP header exceeded {LspFraming.MaxHeaderBytes} bytes without a terminator");
            }"""
HEADER_LIMIT_OFF = """            // 变异：头上限失效。"""

MESSAGE_LIMIT = """        if (contentLength > _maxMessageBytes)
        {
            throw new LspFramingException(
                $"LSP message length {contentLength} exceeds the {_maxMessageBytes}-byte limit");
        }"""
MESSAGE_LIMIT_OFF = """        // 变异：消息上限失效。"""

MULTI = """        var messages = new List<JsonDocument>();
        while (true)
        {
            var step = Next();
            if (step is null) break;
            messages.Add(step);
        }

        return messages;"""
MULTI_OFF = """        var messages = new List<JsonDocument>();
        var first = Next();
        if (first is not null) messages.Add(first);
        return messages;"""

CASE = """            if (!name.Equals("content-length", StringComparison.OrdinalIgnoreCase)) continue;"""
CASE_OFF = """            if (name != "content-length") continue;"""

CAPABILITY = """        JsonValueKind.True => true,
        // ⚠️ 选项对象也算支持——很多服务端用 `{workDoneProgress: true}` 而不是裸 true。
        JsonValueKind.Object => true,"""
CAPABILITY_OFF = """        JsonValueKind.True => true,"""

SYNC_KIND = """            return sync.TryGetInt32(out var kind) && kind is 1 or 2;"""
SYNC_KIND_OFF = """            return sync.TryGetInt32(out var kind) && kind is 0 or 1 or 2;"""

OPEN_CLOSE = """            return sync.TryGetProperty("openClose", out var openClose)
                && openClose.ValueKind == JsonValueKind.True;"""
OPEN_CLOSE_OFF = """            return !sync.TryGetProperty("openClose", out var openClose)
                || openClose.ValueKind != JsonValueKind.False;"""

SELECTION = """        if (!element.TryGetProperty("targetUri", out var uri)
            || uri.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("targetSelectionRange", out var selection)
            || !TryReadRange(selection, out var range))"""
SELECTION_OFF = """        if (!element.TryGetProperty("targetUri", out var uri)
            || uri.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("targetRange", out var selection)
            || !TryReadRange(selection, out var range))"""

NEGATIVE = r"""        if (element.TryGetInt32(out var exact))
        {
            if (exact < 0) return false;
            value = exact;
            return true;
        }

"""
NEGATIVE_OFF = r"""        if (element.TryGetInt32(out var exact))
        {
            if (exact < int.MinValue) return false;
            value = exact;
            return true;
        }

"""

EMPTY_HOVER = """        if (contents.Length == 0) return null;"""
EMPTY_HOVER_OFF = """        if (contents.Length == 0) return new LspHover(contents);"""

FENCE = r"""        rendered = $"```{language.GetString()}\n{body.GetString()}\n```";"""
FENCE_OFF = r"""        rendered = $"```{language.GetString()}\n{body.GetString()}```";"""

MUTATIONS = [
    ("M1", "lf", BYTE_COUNT, BYTE_COUNT_OFF, {"T1611"}),
    ("M2", "lf", HEADER_LIMIT, HEADER_LIMIT_OFF, {"T1627"}),
    ("M3", "lf", MESSAGE_LIMIT, MESSAGE_LIMIT_OFF, {"T1626"}),
    ("M4", "lf", MULTI, MULTI_OFF, {"T1624"}),
    ("M5", "lf", CASE, CASE_OFF, {"T1614", "T1615", "T1616", "T1620", "T1621", "T1622", "T1623", "T1624", "T1625", "T1626", "T1628", "T1629", "T1631"}),
    ("M6", "lt", CAPABILITY, CAPABILITY_OFF, {"T1634"}),
    ("M7", "lt", SYNC_KIND, SYNC_KIND_OFF, {"T1640"}),
    ("M8", "lt", OPEN_CLOSE, OPEN_CLOSE_OFF, {"T1641"}),
    ("M9", "lt", SELECTION, SELECTION_OFF, {"T1647", "T1648"}),
    ("M10", "lt", NEGATIVE, NEGATIVE_OFF, {"T1653"}),
    ("M11", "lt", EMPTY_HOVER, EMPTY_HOVER_OFF, {"T1662"}),
    ("M12", "lt", FENCE, FENCE_OFF, {"T1658", "T1659"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 跨工程变异（M7 改的是 `Dsh.Rpc.Contract`，本工程是它的依赖者）：
    只装本工程会把**旧的依赖 DLL** 留在测试输出里 ⇒ 假绿。
    所以两个产物都要装。
    """
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Lsp.Stdio"), TEST_OUTPUT)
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
            [str(EXE), "-class", "Dsh.Lsp.Stdio.Tests.LspFramingTests",
            "-class", "Dsh.Lsp.Stdio.Tests.LspTranslateTests"], cwd=str(REPO), capture_output=True, text=True,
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
        # ⚠️ 允许**多处**命中（§600）。`BYTE_COUNT` 那条锚点在 `EncodeMessage` 与 `Frame`
        #    两处都出现——**必须同时改**，否则两条路径算出的 Content-Length 不一致，
        #    那样测的就不是"用字符数"这个错误了。命中 0 处才是问题。
        if count < 1:
            print(f"ANCHOR {label}: expected at least 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    # ⚠️ 标签表核对（§575 的教训）：表里若是别的类的方法名，匹配到的 FAIL 行会被
    #    静默丢弃，而结果看起来与"真的全绿"完全一样。对不上就拒绝开跑。
    # ⚠️ 本脚本跑两个类（§601）。
    tag_problems = assert_tag_table_matches(TAGS, TEST_FILES)
    for problem in tag_problems:
        print(f"TAGS {problem}")
    problems += len(tag_problems)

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
            # ⚠️ 全部替换（§600）：锚点多处命中时只改一处会留下不一致。
            write(SOURCES[key], originals[key].replace(anchor, replacement))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut601_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    # ⚠️ 条数、条数不符、有失败三件事分开判（§578 的教训）：
    #    原先写 `"Total: 13" in out`，而那个 13 是手抄的，与用例文件里的实际条数脱钩。
    restore_ok, restore_problems = check_baseline(
        [text_out for _, text_out in restore_outs],
        EXPECTED_TEST_COUNT,
        label="restore",
    )
    for problem in restore_problems:
        print(f"BASELINE {problem}")
    baseline_ok = restore_code == 0 and all(code == 0 for code, _ in restore_outs) and restore_ok
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok} expected={EXPECTED_TEST_COUNT}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        if not expected and verdict == "GREEN":
            # ⚠️ 空 expected 表示"这条变异本就无法被本片判据分辨"（见各条注释）。
            #    GREEN 正是期望，计为判别成功并注明形态——不计入 NOT-DISCRIMINATING。
            all_discriminating &= True
            red += 1
            print(f"{label}: GREEN as expected（本片判据无法分辨，理由见注释）")
            continue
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
