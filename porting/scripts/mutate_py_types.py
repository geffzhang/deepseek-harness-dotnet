"""§194 的变异测试（B3.6e：`py-types.ts` 的 Python SDK 投影 ＋ 自带 NFKC / 大小写表）。

模板照 §193 那份（`mutate_ts_types.py`），五条硬要求原样保留：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、
脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**（§185：被 SIGTERM 打断时 `finally`
不跑，先拍快照会把脏源码写进 pristine）。

与上一片不同的两点：

1. **一片三条通道**：`PyTypes.cs`（渲染层）、`Nfkc.cs`（归一化）、`JsCase.cs`（大小写映射），
   三者都在 `Dsh.Tools`，所以 `SOURCES` 仍是整个目录（快照按目录走），判据跑同一个 exe。
2. **两条变异打在生成表的消费端**（`Nfkc` 不看多码位展开、`JsCase` 不看展开表），而不是
   打在 `.g.cs` 上——生成文件是产物，手改它既不可复现、也证明不了任何事。

  M1  `camelCase` 重复拼接（本片那个真 bug 的还原）
  M2  永不加 `Tool` 前缀
  M3  加前缀之后不再归一
  M4  `IsBareIdentifier` 去掉 NFKC 稳定条件
  M5  首字符判据用 `XID_Continue` 而不是 `XID_Start`
  M6  软关键字进 `Reserved`
  M7  去掉"改名改编"判据
  M8  `Reserved` 去掉 `__debug__`
  M9  方法形态去掉"下划线开头"判据
  M10 `Pad` 一级两个空格
  M11 `IsClosed` 放宽成"读出来不是 true"
  M12 封闭空对象退化成任意 dict
  M13 开放空对象也声明成 TypedDict
  M14 `MaxListNesting` 180 → 200
  M15 `MaxClassNameBase` 120 → 4000（等于不封顶）
  M16 截断时不丢落单的代理半
  M17 `childClassName` 不归一
  M18 碰撞扫描不跳过已占用的序号
  M19 `oneOf` 分支名不带序号
  M20 `const` 不渲染
  M21 大整数不走 `BigInteger`
  M22 字符串字面量不走 `JsText.Quote`
  M23 docstring 不做反斜杠/引号转义
  M24 不转义控制字符
  M25 不转义孤立代理
  M26 `IsEcmaWhitespace` 换成 `char.IsWhiteSpace`
  M27 docstring 放到签名之前
  M28 恒补 `pass`
  M29 排序整段去掉
  M30 `typing` 行恒列全部符号
  M31 联合分隔符不带空格
  M32 `Nfkc` 不看多码位展开表
  M33 `Nfkc` 去掉 Hangul 的 L＋V 合成
  M34 `JsCase` 不看多字符展开表
  M35 `TypeText` 联合多一支（**预期 BUILD-FAILED**）

⚠️ **M35 是"预期编译失败"，不是事故。** 往 `TypeText` 的联合里加一支（`FrameKind`）而
`Materialize` 的 `switch` 表达式没有对应臂 ⇒ `CS8509`。它证明的正是 §190／§193／§195 想要的
东西：**漏一支在联合上是编译错误**（抽象记录层次上只是一次静默跳过）。同族先例：§187 的
`CS9385`、§192 的 `M28`、§193 的 `M29`。**这一格不计入"红"账。**

⚠️ 故意**不写**的几条：
  · `RenderType` 的 `catch (Exception)` 没有对应变异——把它收窄成只接 `JsonSchemaError`
    在正常输入下**结论不变**（畸形树都是守卫抛的那种），是一条哑变异。它的价值由
    `IsTotalAndDegrades…` 的正对照承担。
  · 深度 10 万那条链没有"改成递归"的变异：递归的失败形态是**测试宿主整个消失**
    （.NET 栈溢出不可捕获），同 §192／§193 的处理。
  · 「类名越深越慢」那两条（4000 / 60000 层）没有"去掉传播处截断"的变异：它退化成超时
    而不是红，如实记 TIMEOUT 即可，而 M15 已经从**结论**那一侧钉住了封顶。

⚠️ **两条第一轮"绿"的处置（都是实测之后才定的，不是预判）**：

  · **M11 绿，且本仓不可观测**——`value is false` 与 `value is not true` 只在
    `additionalProperties` 取 `null`／数字／schema 形时给出不同结论，而受支持子集守卫
    **要求它必须是布尔**（`JsonSchemaGuard` 第 478 行：`is not bool` ⇒ 违规）。生产路径上
    进到 `IsClosed` 的节点都已经断言过，所以这条差异在两侧都不可达。**不当覆盖算**，与
    §191 的 M27 同族（同一后果两道闸门）。
  · **M18 第一轮绿，是判据没牙齿，已补判据**——上游那个同名用例只占掉**一个**后缀，
    于是 `while` 跳一格与 `if` 只跳一格给出同一结果。补了
    `CountsPastSeveralTakenSuffixesInsteadOfSkippingOne`（三个兄弟占掉 `…Phase` / `…Phase2` /
    `…Phase3`）之后 M18 才红：写成 `if` 会**发出两个同名类**（模型看到的字段表少一半）。
    这正是"夹具的默认规模把问题绕过"那一族——**`expected-hit` 写对了、判据却够不着**。

⚠️ **被 `timeout` 打断会把源码留在变异态**（本片实测一次）：`finally` 不跑 ⇒ 既没还原、
锁文件也留着（下一次 RUN 直接报 `ANOTHER RUN IN PROGRESS`）。而且 `git status` **帮不上忙**
——本片的新文件都还是未跟踪状态，`M` 只会出现在改过的旧文件上。处置：删锁 ＋ 拿
`mut-pytypes-pristine` 逐文件 `diff -q` 对撞后覆盖还原，**不要**用 `git checkout --`（§本仓教训 17）。

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "tools": REPO / "src" / "Dsh.Tools",
}
TEST = REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-pytypes-pristine"
LOCK = PRISTINE.parent / "mut-pytypes.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-pytypes-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

PY = "PyTypes.cs"
NF = "Nfkc.cs"
JC = "JsCase.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
SUBSET = "MapsTheDefineToolSubset"
TOTAL = "IsTotalAndDegradesUnsupportedConstructsToAny"
LITERAL = "LeansOnJsonStringifyToKeepALiteralParseable"
NEL = "PassesNelAndTheLineAndParagraphSeparatorsThroughRaw"
EXACT = "EmitsExactDigitsForABeyondSafeRangeIntegerLiteral"
DECLARE = "DeclaresIdentifierToolsAsMethodsAndListsExoticNamesAsComments"
PROGRAM_FIRST = "ListsTheProgramBeforeItsDescription"
NOTREQ = "RendersRequiredAsPlainFieldsAndOptionalAsNotRequired"
PREFIX = "PrefixesToolWhenTheHeadIsNotAnIdentifierAndDegradesMalformedSchemas"
ALLOPT = "TreatsEveryFieldAsOptionalWithoutARequiredArray"
MODE = "RendersAnEnumInsideAnObjectPropertyAsALiteralField"
NESTED = "RendersOneLevelOfNestedObjectAsItsOwnNamedTypedDictDeclaredBeforeTheParent"
ONEOFOBJ = "RendersAOneOfOfObjectBranchesAsAUnionOfNamedTypedDictsDeclaredBeforeTheParent"
CTXFREE = "DegradesAContextFreeOneOfOfObjectBranchesToAUnionOfDicts"
COUNTER = "SuffixesACounterWhenTwoToolsCamelCaseToTheSameClassBase"
DEEPCHAIN = "CapsClassNameLengthSoADeepSingleFieldChainStaysLinear"
SIBLING = "SkipsAnAlreadyTakenCounterSuffixWhenASiblingObjectOccupiesIt"
RESERVEDTOOL = "ReferencesTheNamedTypedDictFromAReservedToolToo"
ILLEGALFIELD = "DegradesAnObjectWhenAFieldNameIsNotALegalPythonAttribute"
SOFT = "KeepsSoftKeywordFieldNamesAsTypedDictFields"
NONASCII = "KeepsANonAsciiFieldNameAsATypedDictFieldAndDerivesItsClassName"
NFKCFIELD = "DegradesAFieldNameThatNfkcNormalizesToSomethingElse"
ZWNJ = "KeepsZwnjInANameTailWhileRejectingItAtANameHead"
LIGATURE_NAME = "SubscriptsAToolNameThatNfkcNormalizesWhileDeclaringAPlainUnicodeOne"
CASETABLE = "DerivesAClassNameThroughTheCaseMappingTable"
ASTRAL = "DropsASurrogateHalfRatherThanCuttingAPairWhenCappingAnAstralBase"
SEAM = "NormalizesTheSeamTheToolPrefixCreates"
JAMO_JOIN = "NormalizesAClassNameJoinWhereTwoSeparatelyStableSegmentsCompose"
FOLD = "RoutesAFoldCollisionThroughTheCounterThatRawByteDedupWouldMiss"
ARGONEOF = "NamesBothBranchesOfAOneOfOfObjectsOnTheArgumentSide"
CLOSEDEMPTY = "DeclaresAClosedEmptyObjectWithOmittedPropertiesAsAnEmptyTypedDict"
OPENEMPTY = "DegradesAnOpenObjectWithOmittedPropertiesToDictOfAny"
DOCS = "RendersDocstringsForDescriptionsAndOrdersEmissions"
DOCFIRST = "PlacesADocstringAsTheFirstStatementOfItsOwnMethodBody"
ORDERS = "OrdersSubscriptEntriesAgainstMethodsByName"
DETERMINISTIC = "IsDeterministicAcrossInputOrder"
EMPTY = "RendersPassAndMinimalImportForAnEmptyToolSet"
NODESC = "OmitsTheDocstringAndCommentWhenASchemaHasNoDescription"
OPENNESS = "MarksAnOpenObjectTypedDictAndDeclaresAClosedEmptyObject"
DEEPARRAY = "RendersADeeplyNestedArrayWithoutExhaustingTheStackAndCapsAtTheBracketLimit"
UNDERCAP = "KeepsAChainJustUnderTheCapExactAndRestartsNestingPerField"
CAPARG = "CapsTheArgumentAnnotationTheSiteWhoseEnclosingParenStaysOpen"
LINONEOF = "RendersADeeplyNestedOneOfChainInLinearTime"
LINOBJECT = "NamesADeepOneOfObjectChainInLinearTime"
LONGNAME = "CapsTheClassNameForAToolWhoseNameExceedsTheBaseLimit"
SUBSETPASS = "EmitsPassForASubscriptOnlyToolSet"
MANGLER = "DegradesAFieldThatWouldBeNameMangledWhileKeepingDunders"
DEBUG = "DegradesAnObjectWithADebugField"
UNDERSCORE = "RoutesEveryUnderscoreLeadingToolNameToSubscriptAccess"
NAMEQUOTE = "QuotesAToolNameThroughTheSameJsonStringifyTheLiteralPathDependsOn"
ESCAPE_QUOTES = "EscapesQuotesAndBackslashesInDescriptions"
CONTROL = "EscapesUnprintableControlCharacters"
SURROGATE = "EscapesUnpairedSurrogates"
# NfkcTests / JsCaseTests
NF_ASCII = "LeavesEveryAsciiCharacterAlone"
NF_EXPAND = "ExpandsCompatibilityDecompositions"
NF_COMPOSE = "ComposesABaseWithAFollowingMarkAcrossTheBoundary"
NF_HANGUL = "ComposesHangulJamo"
NF_NOPAIR = "KeepsPairsThatDoNotCompose"
NF_LONE = "PassesLoneSurrogatesThrough"
NF_CCC = "DoesNotReorderCombiningMarksWithinOneBase"
NF_ORDER = "EmitsTablesInAscendingOrder"
JC_EXPAND = "ExpandsMultiCharacterMappings"
JC_SINGLE = "MapsSingleCharactersAndLeavesTheRestAlone"
JC_LONE = "LeavesLoneSurrogatesAlone"
JC_RECENT = "UsesTheEngineTableForRecentRows"
JC_ORDER = "EmitsRangesInAscendingOrder"

MUTATIONS = [
    (
        "M1 camelCase 重复拼接",
        [(PY,
          "            builder.Append(UpperFirst(part));",
          "            builder.Append(UpperFirst(part)).Append(part, 1, part.Length - 1);")],
        [DECLARE, NONASCII],
    ),
    (
        "M2 永不加 Tool 前缀",
        [(PY,
          '        return Nfkc.Apply(startsWithIdentifier ? joined : "Tool" + joined);',
          "        return Nfkc.Apply(joined);")],
        [PREFIX, ZWNJ, SEAM],
    ),
    (
        "M3 加前缀之后不再归一",
        [(PY,
          '        return Nfkc.Apply(startsWithIdentifier ? joined : "Tool" + joined);',
          '        return startsWithIdentifier ? joined : "Tool" + joined;')],
        [SEAM],
    ),
    (
        "M4 IsBareIdentifier 去掉 NFKC 稳定条件",
        [(PY,
          "        return string.Equals(Nfkc.Apply(name), name, StringComparison.Ordinal);",
          "        return true;")],
        [NFKCFIELD],
    ),
    (
        "M5 首字符判据用 XID_Continue",
        [(PY,
          "                if (rune.Value != '_' && !XidProperties.IsXidStart(rune))",
          "                if (rune.Value != '_' && !XidProperties.IsXidContinue(rune))")],
        [ZWNJ],
    ),
    (
        "M6 软关键字进 Reserved",
        [(PY,
          '        "return", "try", "while", "with", "yield",',
          '        "return", "try", "while", "with", "yield", "match", "case", "type",')],
        [SOFT],
    ),
    (
        "M7 去掉改名改编判据",
        [(PY,
          '        && !(name.StartsWith("__", StringComparison.Ordinal) && !name.EndsWith("__", StringComparison.Ordinal));',
          "        ;")],
        [MANGLER],
    ),
    (
        "M8 Reserved 去掉 __debug__",
        [(PY, '        "__debug__",\n', "")],
        [DEBUG],
    ),
    (
        "M9 方法形态去掉下划线判据",
        [(PY,
          "            if (IsBareIdentifier(schema.Name) && !Reserved.Contains(schema.Name) && !schema.Name.StartsWith('_'))",
          "            if (IsBareIdentifier(schema.Name) && !Reserved.Contains(schema.Name))")],
        [UNDERSCORE],
    ),
    (
        "M10 Pad 一级两个空格",
        [(PY,
          "    private static string Pad(int indent) => new(' ', indent * 4);",
          "    private static string Pad(int indent) => new(' ', indent * 2);")],
        [NOTREQ, DOCS],
    ),
    (
        "M11 IsClosed 放宽",
        [(PY,
          '        node.TryRead("additionalProperties", out var value) && value is false;',
          '        node.TryRead("additionalProperties", out var value) && value is not true;')],
        [OPENNESS],
    ),
    (
        "M12 封闭空对象退化成 dict",
        [(PY,
          "                        if (entries.Count == 0 && !IsClosed(node))",
          "                        if (entries.Count == 0)")],
        [CLOSEDEMPTY],
    ),
    (
        "M13 开放空对象也声明 TypedDict",
        [(PY,
          "                        if (entries.Count == 0 && !IsClosed(node))",
          "                        if (entries.Count == 0 && IsClosed(node))")],
        [OPENEMPTY],
    ),
    (
        "M14 MaxListNesting 180 → 200",
        [(PY, "    private const int MaxListNesting = 180;", "    private const int MaxListNesting = 200;")],
        [DEEPARRAY],
    ),
    (
        "M15 MaxClassNameBase 120 → 4000",
        [(PY, "    private const int MaxClassNameBase = 120;", "    private const int MaxClassNameBase = 4000;")],
        [DEEPCHAIN, LINOBJECT, LONGNAME],
    ),
    (
        "M16 截断时不丢落单的代理半",
        [(PY,
          "            : char.IsHighSurrogate(baseName[MaxClassNameBase - 1])\n"
          "                ? baseName[..(MaxClassNameBase - 1)]\n"
          "                : baseName[..MaxClassNameBase];",
          "            : baseName[..MaxClassNameBase];")],
        [ASTRAL],
    ),
    (
        "M17 childClassName 不归一",
        [(PY,
          "        CapClassNameBase(Nfkc.Apply(baseName + segment));",
          "        CapClassNameBase(baseName + segment);")],
        [JAMO_JOIN, FOLD],
    ),
    (
        "M18 碰撞扫描不跳过",
        [(PY,
          "            while (state.UsedClassNames.Contains(capped + next.ToString(CultureInfo.InvariantCulture)))",
          "            if (state.UsedClassNames.Contains(capped + next.ToString(CultureInfo.InvariantCulture)))")],
        [SIBLING],
    ),
    (
        "M19 oneOf 分支名不带序号",
        [(PY,
          "                            ChildClassName(frame.ClassName, (index + 1).ToString(CultureInfo.InvariantCulture)),",
          "                            ChildClassName(frame.ClassName, string.Empty),")],
        [ONEOFOBJ, ARGONEOF],
    ),
    (
        "M20 const 不渲染",
        [(PY,
          '        if (node.TryRead("const", out var constant))\n'
          "        {\n"
          '            state.Typing.Add("Literal");\n'
          '            return $"Literal[{PyScalar(constant)}]";\n'
          "        }\n\n",
          "")],
        [TOTAL],
    ),
    (
        "M21 大整数不走 BigInteger",
        [(PY,
          "        double.IsFinite(value) && Math.Floor(value) == value && Math.Abs(value) > 9007199254740991d\n"
          "            ? new BigInteger(value).ToString(CultureInfo.InvariantCulture)\n"
          "            : JsNumbers.Format(value);",
          "        JsNumbers.Format(value);")],
        [EXACT],
    ),
    (
        "M22 字符串字面量不走 JsText.Quote",
        [(PY,
          "        string text => JsText.Quote(text),",
          '        string text => "\\"" + text + "\\"",')],
        [LITERAL, NAMEQUOTE],
    ),
    (
        "M23 docstring 不做转义",
        [(PY,
          '        var escaped = collapsed\n'
          '            .Replace("\\\\", "\\\\\\\\", StringComparison.Ordinal)\n'
          '            .Replace("\\"", "\\\\\\"", StringComparison.Ordinal);',
          "        var escaped = collapsed;")],
        [ESCAPE_QUOTES],
    ),
    (
        "M24 不转义控制字符",
        [(PY,
          "            if (character is >= '\\u0000' and <= '\\u0008'\n"
          "                or >= '\\u000e' and <= '\\u001f'\n"
          "                or >= '\\u007f' and <= '\\u009f')\n"
          "            {\n"
          '                builder.Append("\\\\x").Append(((int)character).ToString("x2", CultureInfo.InvariantCulture));\n'
          "                index++;\n"
          "                continue;\n"
          "            }\n\n",
          "")],
        [CONTROL],
    ),
    (
        "M25 不转义孤立代理",
        [(PY,
          "            if (char.IsSurrogate(character))\n"
          "            {\n"
          '                builder.Append("\\\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));\n'
          "                index++;\n"
          "                continue;\n"
          "            }\n\n",
          "")],
        [SURROGATE],
    ),
    (
        "M26 IsEcmaWhitespace 换成 char.IsWhiteSpace",
        [(PY,
          "    private static bool IsEcmaWhitespace(char character) =>\n"
          "        character is '\\t' or '\\n' or '\\v' or '\\f' or '\\r' or ' '\n"
          "            or '\\u00a0' or '\\u1680' or '\\u2028' or '\\u2029' or '\\u202f' or '\\u205f' or '\\u3000' or '\\ufeff'\n"
          "        || character is >= '\\u2000' and <= '\\u200a';",
          "    private static bool IsEcmaWhitespace(char character) => char.IsWhiteSpace(character);")],
        [CONTROL, NEL],
    ),
    (
        "M27 docstring 放到签名之前",
        [(PY,
          "                members.Add(doc.Count > 0 ? signature : signature + \" ...\");\n"
          "                members.AddRange(doc);",
          "                members.AddRange(doc);\n"
          "                members.Add(doc.Count > 0 ? signature : signature + \" ...\");")],
        [DOCFIRST],
    ),
    (
        "M28 恒补 pass",
        [(PY,
          "        List<string> bodyLines = statements > 0 ? members : [Pad(1) + \"pass\", .. members];",
          "        List<string> bodyLines = [Pad(1) + \"pass\", .. members];")],
        [ORDERS],
    ),
    (
        "M29 排序整段去掉",
        [(PY,
          "        foreach (var schema in schemas.OrderBy(static schema => schema.Name, StringComparer.Ordinal))",
          "        foreach (var schema in schemas)")],
        [DETERMINISTIC],
    ),
    (
        "M30 typing 行恒列全部符号",
        [(PY,
          "        var imports = string.Join(\", \", TypingOrder.Where(state.Typing.Contains));",
          "        var imports = string.Join(\", \", TypingOrder);")],
        [NOTREQ, MODE, EMPTY],
    ),
    (
        "M31 联合分隔符不带空格",
        [(PY,
          '    private static readonly LeafText UnionSeparator = new(" | ");',
          '    private static readonly LeafText UnionSeparator = new("|");')],
        [ONEOFOBJ, ARGONEOF],
    ),
    (
        "M32 Nfkc 不看多码位展开表",
        [(NF, "        var multiIndex = MultiIndex(codePoint);", "        var multiIndex = -1;")],
        [NFKCFIELD, NF_EXPAND],
    ),
    (
        "M33 Nfkc 去掉 Hangul L＋V 合成",
        [(NF,
          "        if (first is >= LBase and < LBase + LCount && second is >= VBase and < VBase + VCount)\n"
          "        {\n"
          "            composite = SBase + (((first - LBase) * VCount) + (second - VBase)) * TCount;\n"
          "            return true;\n"
          "        }",
          "        if (first is >= LBase and < LBase + LCount && second is >= VBase and < VBase + VCount)\n"
          "        {\n"
          "            composite = 0;\n"
          "            return false;\n"
          "        }")],
        [JAMO_JOIN, FOLD, NF_HANGUL],
    ),
    (
        "M34 JsCase 不看多字符展开表",
        [(JC,
          "        if (JsCaseTables.Expansion(codeUnit) is { } expansion)\n"
          "        {\n"
          "            return expansion;\n"
          "        }\n\n",
          "")],
        [LIGATURE_NAME, JC_EXPAND],
    ),
    (
        "M35 TypeText 联合多一支（**预期 BUILD-FAILED**）",
        [(PY,
          "    private union TypeText(LeafText, PrefixText, JoinText);",
          "    private union TypeText(LeafText, PrefixText, JoinText, FrameKind);")],
        [],
    ),
]


def run(cmd, timeout=600, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    return SOURCES["tools"] / filename


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for tag, source in SOURCES.items():
        bucket = PRISTINE / tag
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for tag, source in SOURCES.items():
        for path in (PRISTINE / tag).iterdir():
            target = source / path.name
            shutil.copyfile(path, target)
            os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            return match
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return re.match(r"(?P<all>.*)", f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}")
    return None


def check_fragments():
    problems = 0
    for label, patches in ((entry[0], entry[1]) for entry in MUTATIONS):
        for filename, old, _new in patches:
            target = target_of(filename)
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()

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
    for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。顺序是**基线在前、快照在后**（§185）。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    snapshot()
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename)
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
