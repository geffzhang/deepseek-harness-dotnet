r"""§284 的变异测试（上游 `packages/core/tools/tests/properties.spec.ts`
的 `describe('schema DSL properties')` `:130`／`:136`／`:142`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§283 沿用，
本片是第八次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.Tools` 一份 pristine 里**，改到两个源文件：
`AuthorSchema.cs`（隐式参数根的 `required`／`additionalProperties`、声明序、
`ValidateArgs` 的根标签）与 `JsonSchemaValueValidation.cs`（匿名根标签、
缺必填项文案、`oneOf` 命中数、无约束节点）。只跑 `Dsh.Tools.Tests.exe` ⇒
`extra` 来源限定在该工程。

判据名字（`test/Dsh.Tools.Tests/SchemaDslPropertiesTests.cs`）：
  · T1 COMPILE = CompileParameterSpecIsTotalForEverySpecShape        (`:130`)
  · T2 TOTAL   = ValidateArgsIsTotalForEverySpecAndAnyInput          (`:136`)
  · T3 DUAL    = GeneratedArgsPassValidateArgsForEverySpecShape      (`:142`)

⚠️ 三条都是「一套 8 个边界样本 × 独立 oracle」的组合性判据，既有
`AuthorSchemaTests` / `JsonSchemaValueValidationTests` 是固定单点样本 ⇒
同一处生产改动既打新判据、也打同因既有落点。第一轮 `COLLATERAL` 留空，
按实测逐条点名补，不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§283**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
自愈重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ `c294_names(out)` 按症状族识别。
**构建失败只看退出码**并另存原始输出；不打 `if (false)`；片段不引入新 `using`。
"""

import importlib.util
import os
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
BASE = REPO / "porting" / "scripts" / "mut_staged_pre_step_input.py"

_spec = importlib.util.spec_from_file_location("mut276_base", BASE)
base = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(base)

TEMP = Path(os.environ.get("TEMP", r"C:\Windows\Temp"))
base.STEM = "mut-schema-dsl-properties"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {"Dsh.Tools": REPO / "src" / "Dsh.Tools"}
base.TEST = REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"
base.TOTAL_FLOOR = 358
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AUTHOR = "AuthorSchema.cs"
VALIDATION = "JsonSchemaValueValidation.cs"
base.FILES = {
    AUTHOR: base.SOURCES["Dsh.Tools"] / AUTHOR,
    VALIDATION: base.SOURCES["Dsh.Tools"] / VALIDATION,
}

T1 = "CompileParameterSpecIsTotalForEverySpecShape"
T2 = "ValidateArgsIsTotalForEverySpecAndAnyInput"
T3 = "GeneratedArgsPassValidateArgsForEverySpecShape"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 隐式参数根：required 只在非空时落地。
ROOT_REQUIRED = r"""        if (compiled.Required is not null)
        {
            schema["required"] = compiled.Required;
        }"""

# 属性任务倒着压栈 ⇒ 出栈即声明序（唯一）。
DECL_ORDER = r"""        for (var index = keys.Count - 1; index >= 0; index--)"""

# 隐式参数根的两条键（唯一）。
ROOT_OBJECT = r"""            ["type"] = JsonSchemaTypes.Object,
            ["properties"] = compiled.Properties,"""

# ValidateArgs 把空串根标签传下去（唯一）。
VALIDATE_ARGS = r"""        JsonSchemaValueValidation.Validate(CompileParameterSpec(spec), args, path: string.Empty);"""

# 空 path 的根标签（唯一）。
IMPLICIT_ROOT = r"""    private const string ImplicitRootLabel = "arguments";"""

# 缺必填项的文案（唯一；用三单引号避开 `\"` 与三双引号歧义）。
MISSING_REQUIRED = r'''                                violations.Add($"missing required property \"{PropertyPath(frame.Path, key)}\"");'''

# oneOf 收尾：恰一支命中（唯一）。
ONEOF_MATCH = r"""                        Finish(frame.Matches == 1"""

# 无 type 的无约束节点：只要值无损就放行（唯一）。
UNCONSTRAINED = r"""                    Finish(SafelyIsLossless(frame.Value) ? [] : LosslessValueViolation(frame.Path));"""

MUTATIONS = [
    (
        # ① 全可选样本也落地 `required: []` ⇒ T1 的「全可选时整个键缺席」红。
        #    校验侧空数组不产生违规 ⇒ T2／T3 绿得有理。
        "M1 全可选也写 required 键",
        [(AUTHOR, ROOT_REQUIRED,
          r"""        schema["required"] = compiled.Required ?? new List<string>();""")],
        [T1],
    ),
    (
        # ② 属性任务正着压栈 ⇒ required 数组变成字典序／反声明序，
        #    T1 的逐字声明序（flat-scalars 的 ["a","c"]）红。
        "M2 required 收集序反转",
        [(AUTHOR, DECL_ORDER,
          r"""        for (var index = 0; index < keys.Count; index++)""")],
        [T1],
    ),
    (
        # ③ 隐式参数根自己声明 additionalProperties ⇒ T1 的「根不声明开闭」红；
        #    true 不产生多余键违规 ⇒ T2／T3 绿得有理。
        "M3 根声明 additionalProperties",
        [(AUTHOR, ROOT_OBJECT,
          r"""            ["type"] = JsonSchemaTypes.Object,
            ["properties"] = compiled.Properties,
            ["additionalProperties"] = true,""")],
        [T1],
    ),
    (
        # ④ ValidateArgs 传 "value" 而不是空串 ⇒ 非对象顶层文案与
        #    缺必填项路径都换名：T2 的 `"arguments" must be an object` 红，
        #    T3 的「违规里点名那个必填键」也红（"value.a" 不含 `"a"`）。
        "M4 ValidateArgs 根标签换成 value",
        [(AUTHOR, VALIDATE_ARGS,
          r"""        JsonSchemaValueValidation.Validate(CompileParameterSpec(spec), args, path: "value");""")],
        [T2, T3],
    ),
    (
        # ⑤ 只换匿名根标签本身：T2 的正对照红；PropertyPath 仍吃空串 ⇒
        #    T3 的 `missing required property "a"` 不变，绿得有理。
        "M5 匿名根标签换成 value",
        [(VALIDATION, IMPLICIT_ROOT,
          r"""    private const string ImplicitRootLabel = "value";""")],
        [T2],
    ),
    (
        # ⑥ 缺必填项文案去掉路径外的引号 ⇒ T3 的
        #    `violation.Contains($"\"{victim}\"")` 找不到 `"a"` ⇒ 红。
        "M6 缺必填项文案去掉引号",
        [(VALIDATION, MISSING_REQUIRED,
          r'''                                violations.Add($"missing required property {PropertyPath(frame.Path, key)}");''')],
        [T3],
    ),
    (
        # ⑦ oneOf 改成「零支命中才算通过」⇒ one-of-and-integer 样本的生成值
        #    命中 string 分支（matches=1）反被拒 ⇒ T3 红；T2 的正对照只用
        #    flat-scalars，绿得有理。
        "M7 oneOf 命中数判反",
        [(VALIDATION, ONEOF_MATCH,
          r"""                        Finish(frame.Matches == 0""")],
        [T3],
    ),
    (
        # ⑧ 无约束节点一律报「不是无损 JSON」⇒ json-leaf 样本的生成字典被拒
        #    ⇒ T3 红；T2 的正对照只走有 type 的 flat-scalars，绿得有理。
        "M8 无约束节点一律判违规",
        [(VALIDATION, UNCONSTRAINED,
          r"""                    Finish(LosslessValueViolation(frame.Path));""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 第一轮 `RED=8 GREEN=0 OTHER=0`、零 `missed`、零 TIMEOUT／BUILD-FAILED；
# 8 个 PROBLEM 全是同因 `extra`。按 `s284-mut-round1.log` 实测逐条点名，
# 不预判、不改宽 expected 去凑、不补夹具、不删变异。
# ⚠️ M8（无约束节点一律判违规）是打穿全工程的宽变异：凡是把值送进
# 无 type 约束节点的既有判据同因红 ⇒ 标 `RED-BUT-COLLATERAL`，
# 27 条逐条点名，不冒充窄判别性证明。
COLLATERAL = {
    # M1：第一轮实测同因既有落点（2 条）。
    'M1': [
        'CollectsRequiredNamesInDeclarationOrderAndOmitsTheKeywordWhenEmpty',
        'SharesARepeatedSubSchemaWithoutReportingItAsCircular',
    ],
    # M2：第一轮实测同因既有落点（5 条）。
    'M2': [
        'CollectsRequiredNamesInDeclarationOrderAndOmitsTheKeywordWhenEmpty',
        'DeclaresEveryToolInLexicographicOrderWithQuotedKeysForExoticNames',
        'KeepsReplInstructionsWhileOrderingCodeBeforeDescription',
        'ListsCodeBeforeDescriptionForEveryRuntime',
        'RendersObjectsWithRequiredOptionalKeysNestedShapesAndPerPropertyDocs',
    ],
    # M3：第一轮实测同因既有落点（2 条）。
    'M3': [
        'KeepsTheImplicitParameterRootOpenWhilePreservingExplicitObjectOpenness',
        'SharesARepeatedSubSchemaWithoutReportingItAsCircular',
    ],
    # M4：第一轮实测同因既有落点（2 条）。
    'M4': [
        'RejectsMalformedArgumentsBeforeTheBodyRuns',
        'ValidateArgsLabelsTheImplicitRootAsAnAnonymousRoot',
    ],
    # M5：第一轮实测同因既有落点（2 条）。
    'M5': [
        'LabelsTheImplicitRootAsArguments',
        'ValidateArgsLabelsTheImplicitRootAsAnAnonymousRoot',
    ],
    # M6：第一轮实测同因既有落点（7 条）。
    'M6': [
        'OmitsTheLeadingDotForPropertiesAtAnImplicitRoot',
        'RejectsMalformedArgumentsBeforeTheBodyRuns',
        'ReportsRequiredViolationsThenChildrenThenUndeclaredProperties',
        'TreatsAPresentNullAsMissingWhenRequiredThenAcceptsItOnAnOpenObject',
        'UsesOwnPropertiesForRequirednessRecursionAndClosedObjectChecks',
        'ValidateArgsLabelsTheImplicitRootAsAnAnonymousRoot',
        'ValidatesObjectRequirednessNestedValuesAndRawOpenDefaults',
    ],
    # M7：第一轮实测同因既有落点（2 条）。
    'M7': [
        'ValidatesDeeplyNestedExactOneUnionsWithoutUsingTheCallStack',
        'ValidatesExactOneOfSemanticsIncludingOverlap',
    ],
    # M8：第一轮实测同因既有落点（27 条）。
    'M8': [
        'AnUnconstrainedSchemaAcceptsOnlyLosslessJsonValues',
        'BoundsPendingLogWritesWithoutWithholdingSettledValuesFromTheProgram',
        'BridgesTheCallsAndLogsOneEventPerDispatch',
        'ContainsAThrowingDispatchLogListener',
        'DefersImageBearingFinalContentOntoTheOuterResult',
        'DefersSubCallAdditionalContextsOntoTheOuterResult',
        'DeliversAPreExecuteDenyAsABindingRejection',
        'DispatchesAndDurablyLogsArgumentsDeeperThanTheSnapshotStack',
        'DispatchesAndLogsIndependentArgumentSnapshots',
        'DispatchesTheThirdCallWhenThePendingLogBoundAllowsIt',
        'DoesNotDeferImagesRemovedByANestedPostExecuteDecision',
        'ExposesAProtoNamedToolAsAnOrdinaryBinding',
        'ExposesAnOpaqueParentTokenToNestedDispatches',
        'ForwardsANestedTerminalConclusionOntoTheRunResult',
        'KeepsEachConcurrentRunBoundToItsOwnImmutableSchemaSnapshot',
        'KeepsTheBoundSnapshotDetachedFromTheToolDeclaration',
        'KeepsTheDurableContentWithoutAResultPresenter',
        'LogsTheCompleteSubResultContentVerbatim',
        'MapsAPreExecuteCancellationToTheCanonicalBindingRejection',
        'OmitsRunCodeFromTheProgramBindings',
        'RejectsTheProgramSideCallWithTheToolErrorText',
        'RendersDeeplyNestedJsonWithoutRecursionOrQuadraticIndentation',
        'RendersEveryNonStringJsonRootAsPrettyJsonWhilePreservingStringsRaw',
        'ReportsCancellationAfterRejectingALateBindingWithoutDispatchingIt',
        'RunsWithoutAnOwningAgentAndSkipsEventLogging',
        'SerializesConcurrentDispatchesInSubmissionOrder',
        'SettlesTheSubCallWhenAPreExecuteListenerThrows',
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
